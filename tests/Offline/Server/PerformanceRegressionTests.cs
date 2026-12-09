// SPDX-License-Identifier: MIT
// Red-first performance and allocation regression tests modeled after HTR's 32.29 / Auto Loot 0.2.33 report
// (22k-34k world entities, thousands of far candidates, active play vs window-open idle, BlastMining off).
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class PerformanceRegressionTests(ITestOutputHelper output)
{
    private static readonly string[][] Lists =
        [[LootLoop.PickupComponent], [LootLoop.OfferComponent], [LootLoop.InventoryComponent], [LootLoop.LootMarkerComponent]];

    [Fact]
    public void ApplyQueuedSettings_idle_allocates_zero_bytes()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        rig.StepAfter(200);   // warm up player join and initial scan

        var before = GC.GetAllocatedBytesForCurrentThread();
        var count = 0;
        for (var i = 0; i < 1000; i++)
        {
            var applied = rig.Loop.ApplyQueuedSettings();
            count += applied.Count;
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, count);
        output.WriteLine($"ApplyQueuedSettings (1000 idle calls): {allocated} bytes");
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void LootRules_SearchRadius_allocates_zero_bytes()
    {
        var s = new PersonalSettings
        {
            Radius = 20f,
            GroundRadius = 15f,
            CollectiblesRadius = 25f,
            PlantsRadius = 10f,
            CropsRadius = 12f,
            CorpsesRadius = 30f,
            ChestsRadius = 0f,
        };
        _ = LootRules.SearchRadius(s);   // warm up JIT

        var before = GC.GetAllocatedBytesForCurrentThread();
        float sum = 0;
        for (var i = 0; i < 1000; i++) sum += LootRules.SearchRadius(s);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        output.WriteLine($"LootRules.SearchRadius (1000 calls): {allocated} bytes (sum={sum})");
        Assert.Equal(30f * 1000, sum);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void BlastMining_idle_ticks_allocate_zero_bytes()
    {
        var blast = new BlastMining(_ => { }, new IdleBlastWorld());
        uint[] players = [1u];
        blast.SetPlayers(players);
        for (var i = 0; i < 10; i++)
        {
            blast.SetPlayers(players);
            blast.Step();
            blast.AfterStep();
        }

        var b0 = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) blast.SetPlayers(players);
        var allocSet = GC.GetAllocatedBytesForCurrentThread() - b0;

        b0 = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) blast.Step();
        var allocStep = GC.GetAllocatedBytesForCurrentThread() - b0;

        b0 = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) blast.AfterStep();
        var allocAfter = GC.GetAllocatedBytesForCurrentThread() - b0;

        var allocated = allocSet + allocStep + allocAfter;
        output.WriteLine($"BlastMining idle (1000 ticks): total={allocated} (SetPlayers={allocSet}, Step={allocStep}, AfterStep={allocAfter})");
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Paused_window_scans_allocate_zero_bytes_after_warmup()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        var game = new TimedBenchGame(rig.Game, findCostMicros: 0, positionCostMicros: 0);
        var loop = new LootLoop(game, rig.Clock, rig.Data, (_, _) => { }, _ => { }, () => game.Micros);
        loop.Configure(new ServerSettings());
        loop.SetPersonal(rig.Player, new PersonalSettings { OpenDelay = 0 });
        loop.SetWindowOpen(rig.Player, true);
        for (var i = 0; i < 30; i++)
        {
            rig.Clock.NowMs += 16;
            loop.Step();
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        var appliedCount = 0;
        for (var i = 0; i < 600; i++)   // ~10 s at 60 Hz with UI window open
        {
            appliedCount += loop.ApplyQueuedSettings().Count;
            rig.Clock.NowMs += 16;
            loop.Step();
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        output.WriteLine($"Paused window LootLoop (600 ticks / ~100 scans): {allocated} bytes");
        Assert.Equal(0, appliedCount);
        Assert.True(loop.Counters.WindowPauses > 0);
        Assert.True(allocated <= 256, $"allocated {allocated} bytes over 600 paused ticks");
    }

    [Fact]
    public void Big_world_15000_candidates_allocates_little_keeps_step_budget_and_leaves_cooldown_ticks()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        for (var i = 0; i < 15_000; i++)
            rig.Game.Add(LoopRig.Unknown, 100 + (i * 7919L) % 4000, Lists[i % 4]);
        for (var i = 0; i < 40; i++)
            rig.Game.Add(i % 2 == 0 ? LoopRig.Unknown : LoopRig.Twig, 1 + i % 15, i % 2 == 0 ? Lists[i % 4] : [], pickupItem: 1);

        // Timed fake: 1.2 ms per World.Find, 1 us per PositionOf -> ~20 ms total per scan (5-6 steps of 4 ms).
        var bench = new TimedBenchGame(rig.Game, findCostMicros: 1_200, positionCostMicros: 1);
        var loop = new LootLoop(bench, rig.Clock, rig.Data, (_, _) => { }, _ => { }, () => bench.Micros);
        loop.Configure(new ServerSettings());
        loop.SetPersonal(rig.Player, new PersonalSettings { OpenDelay = 0 });

        // Warm up dictionaries and lists for 20 complete scans
        var warmTarget = loop.Counters.ScanCount + 20;
        while (loop.Counters.ScanCount < warmTarget)
        {
            rig.Clock.NowMs += 16;
            loop.Step();
        }

        // Measure 50 complete scans: bytes/scan, step budget, and busy-step duty cycle over 5 seconds
        var scanTarget = loop.Counters.ScanCount + 50;
        long bytes = 0, worst = 0;
        int steps = 0, busy = 0;
        long startScan = loop.Counters.ScanCount;
        while (loop.Counters.ScanCount < scanTarget)
        {
            rig.Clock.NowMs += 16;
            var t0 = bench.Micros;
            var scansBefore = loop.Counters.Scans;
            var completedBefore = loop.Counters.ScanCount;
            var b0 = GC.GetAllocatedBytesForCurrentThread();
            loop.Step();
            var b1 = GC.GetAllocatedBytesForCurrentThread();
            var stepSpent = bench.Micros - t0;
            var dBytes = b1 - b0;
            bytes += dBytes;
            steps++;
            if (stepSpent > 0 || loop.Counters.Scans != scansBefore || loop.Counters.ScanCount != completedBefore) busy++;
            if (stepSpent > worst) worst = stepSpent;
        }
        var scansDone = loop.Counters.ScanCount - startScan;
        var bytesPerScan = (double)bytes / scansDone;
        var busyPct = 100.0 * busy / steps;
        output.WriteLine($"15k candidates ({scansDone} scans, {steps} steps): {bytesPerScan:0} bytes/scan, worst step {worst} us, busy steps {busy}/{steps} ({busyPct:0.0}%)");

        Assert.True(worst <= LootLoop.StepBudgetMicros + 1_200, $"worst step spent {worst} us");
        Assert.True(bytesPerScan < 2 * 1024, $"allocated {bytesPerScan:0} bytes per scan");
        // Multi-step scans (~80-96 ms) must rest ScanEveryMs after completion instead of running back-to-back on ~90%+ of ticks.
        Assert.True(busyPct < 65.0, $"busy steps {busy}/{steps} ({busyPct:0.0}%) saturated tick loop");
    }

    [Fact]
    public void KilnGame_ReadPickupWithLayout_allocates_zero_bytes_on_stack()
    {
        using var kiln = new KilnHarness();
        var ent = kiln.Entities.Create();
        var raw8 = new byte[8];
        BitConverter.GetBytes(12345u).CopyTo(raw8, 0);
        raw8[5] = 3;
        BitConverter.GetBytes((ushort)7).CopyTo(raw8, 6);
        kiln.Entities.SetBytes(ent, "SpawnTime", raw8);
        var layout8 = new PickupLayout("SpawnTime", 8, 0, 6, 2, 5, true);

        kiln.Run(() =>
        {
            Assert.True(KilnGame.ReadPickupWithLayout(ent, layout8, out var item, out var amount, out var rarity));
            Assert.Equal((12345u, 7, 3), (item, amount, rarity));

            var b0 = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 1000; i++)
                if (!KilnGame.ReadPickupWithLayout(ent, layout8, out _, out _, out _)) throw new Exception("read failed");
            var allocated = GC.GetAllocatedBytesForCurrentThread() - b0;
            output.WriteLine($"KilnGame.ReadPickupWithLayout (1000 stack reads): {allocated} bytes");
            Assert.Equal(0, allocated);

            // Also cover 16B, 28B (classic PickupItem), 32B stack paths and >32B ReadBytes fallback.
            var raw16 = new byte[16];
            BitConverter.GetBytes(222u).CopyTo(raw16, 4);
            raw16[13] = 2;
            BitConverter.GetBytes((ushort)9).CopyTo(raw16, 14);
            var e16 = kiln.Entities.Create();
            kiln.Entities.SetBytes(e16, "SpawnTime", raw16);
            var layout16 = new PickupLayout("SpawnTime", 16, 4, 14, 2, 13, false);

            var raw28 = new byte[28];
            BitConverter.GetBytes(333u).CopyTo(raw28, 0);
            raw28[24] = 4;
            BitConverter.GetBytes((ushort)12).CopyTo(raw28, 26);
            var e28 = kiln.Entities.Create();
            kiln.Entities.SetBytes(e28, "SpawnTime", raw28);
            var layout28 = new PickupLayout("SpawnTime", 28, 0, 26, 2, 24, false);

            var raw32 = new byte[32];
            BitConverter.GetBytes(444u).CopyTo(raw32, 8);
            raw32[29] = 1;
            BitConverter.GetBytes((ushort)15).CopyTo(raw32, 30);
            var e32 = kiln.Entities.Create();
            kiln.Entities.SetBytes(e32, "SpawnTime", raw32);
            var layout32 = new PickupLayout("SpawnTime", 32, 8, 30, 2, 29, false);

            var raw40 = new byte[40];
            BitConverter.GetBytes(555u).CopyTo(raw40, 12);
            raw40[37] = 3;
            BitConverter.GetBytes((ushort)21).CopyTo(raw40, 38);
            var e40 = kiln.Entities.Create();
            kiln.Entities.SetBytes(e40, "SpawnTime", raw40);
            var layout40 = new PickupLayout("SpawnTime", 40, 12, 38, 2, 37, false);

            Assert.True(KilnGame.ReadPickupWithLayout(e16, layout16, out var i16, out var a16, out var r16));
            Assert.Equal((222u, 9, 2), (i16, a16, r16));
            Assert.True(KilnGame.ReadPickupWithLayout(e28, layout28, out var i28, out var a28, out var r28));
            Assert.Equal((333u, 12, 4), (i28, a28, r28));
            Assert.True(KilnGame.ReadPickupWithLayout(e32, layout32, out var i32, out var a32, out var r32));
            Assert.Equal((444u, 15, 1), (i32, a32, r32));
            Assert.True(KilnGame.ReadPickupWithLayout(e40, layout40, out var i40, out var a40, out var r40));
            Assert.Equal((555u, 21, 3), (i40, a40, r40));

            b0 = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 1000; i++)
            {
                if (!KilnGame.ReadPickupWithLayout(e16, layout16, out _, out _, out _)) throw new Exception("16B failed");
                if (!KilnGame.ReadPickupWithLayout(e28, layout28, out _, out _, out _)) throw new Exception("28B failed");
                if (!KilnGame.ReadPickupWithLayout(e32, layout32, out _, out _, out _)) throw new Exception("32B failed");
            }
            var stackAlloc = GC.GetAllocatedBytesForCurrentThread() - b0;
            Assert.Equal(0, stackAlloc);
        });
    }

    [Fact]
    public void CorpsesOnly_enabled_mid_preparation_does_not_evaluate_drops_against_incomplete_fallen_memory()
    {
        var sharedDrop = new Guid("11111111-0000-0000-0000-000000000017");
        var templates = TemplateTable.Parse(new StringReader(LoopRig.TemplatesText +
            "11111111-0000-0000-0000-000000000017\tground\tgeneric,maybeenemy\tBase_LootPickup_Generic_Gravity_Enemy_Test\t\n"));
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.GroundLoot = false; s.Corpses = true; s.CorpsesOnly = false; }, templates: templates);

        // Put the shared drop closer (2.0 m) than the dead enemy corpse (4.0 m) so Target() visits the drop first.
        var drop = rig.Game.Add(sharedDrop, 2.0, [], pickupItem: 7);
        var vukah = rig.Game.Add(LoopRig.Vukah, 4.0, [LootLoop.InventoryComponent]);
        vukah.Dead = true;
        vukah.Slots = [new ContainerSlot(1, 7, 1)];

        // Make Find(LootMarkerComponent) spend the step budget so Step 1 finishes PickupItem + Inventory under CorpsesOnly=false,
        // then pauses before DrainOrdered.
        var bench = new FindCostGame(rig.Game, LootLoop.LootMarkerComponent, LootLoop.StepBudgetMicros);
        var loop = new LootLoop(bench, rig.Clock, rig.Data, (_, _) => { }, _ => { }, () => bench.Micros);
        loop.Configure(new ServerSettings());
        loop.SetPersonal(rig.Player, new PersonalSettings { OpenDelay = 0, GroundLoot = false, Corpses = true, CorpsesOnly = false });

        rig.Clock.NowMs += 200;
        loop.Step();   // scans PickupItem, Offer, Inventory (without RememberFallen), pauses on LootMarkerComponent

        // Player turns CorpsesOnly on between preparation steps.
        loop.SetPersonal(rig.Player, new PersonalSettings { OpenDelay = 0, GroundLoot = false, Corpses = true, CorpsesOnly = true });

        // Finish the in-progress scan. Because the scan's discovery ran with CorpsesOnly=false, it must wait for the next scan
        // instead of evaluating the drop against empty _fallen memory (which would count GroupOff and delay PickupTracker).
        var firstScan = loop.Counters.ScanCount;
        while (loop.Counters.ScanCount == firstScan)
        {
            rig.Clock.NowMs += 16;
            loop.Step();
        }
        Assert.Equal(0, loop.Counters.GroupOff);

        // Next complete scan discovers Vukah into _fallen and loots both corpse and shared drop.
        var nextScan = loop.Counters.ScanCount;
        for (var i = 0; i < 20 && loop.Counters.ScanCount == nextScan; i++)
        {
            rig.Clock.NowMs += 16;
            loop.Step();
        }
        Assert.Contains(rig.Game.Loots, l => l.Host == drop.Id);
    }

    private sealed class FindCostGame(FakeGame inner, string slowComponent, long cost) : IGame
    {
        public long Micros;
        public IReadOnlyList<GamePlayer> Players() => inner.Players();
        public IReadOnlyList<EntityId> Find(string component)
        {
            if (component == slowComponent) Micros += cost;
            return inner.Find(component);
        }
        public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) => inner.Within(candidates, at, radius);
        public WorldPosition? PositionOf(EntityId entity) => inner.PositionOf(entity);
        public bool InAltarBase(WorldPosition at) => inner.InAltarBase(at);
        public Inspected? Inspect(EntityId entity) => inner.Inspect(entity);
        public long SpawnStamp(EntityId entity) => inner.SpawnStamp(entity);
        public string? TemplateName(Guid template) => inner.TemplateName(template);
        public string PickupComponent => inner.PickupComponent;
        public bool PickupItemFromTemplate => inner.PickupItemFromTemplate;
        public bool TryPickupItem(EntityId entity, out uint itemId) => inner.TryPickupItem(entity, out itemId);
        public GroundItem? PickupDetails(EntityId entity) => inner.PickupDetails(entity);
        public bool HasInventory(EntityId entity) => inner.HasInventory(entity);
        public Offer OfferOf(EntityId entity) => inner.OfferOf(entity);
        public bool IsDead(EntityId entity) => inner.IsDead(entity);
        public IReadOnlyList<ContainerSlot>? Slots(EntityId container) => inner.Slots(container);
        public int FreeSlots(EntityId player) => inner.FreeSlots(player);
        public BagRead? Bag(EntityId player) => inner.Bag(player);
        public int StackSizeWish => inner.StackSizeWish;
        public double LootAmountFactor => inner.LootAmountFactor;
        public bool SightAvailable => inner.SightAvailable;
        public SightAnswer LineOfSight(EntityId player, EntityId target, SightSample sample = SightSample.Primary, bool corpse = false) => inner.LineOfSight(player, target, sample, corpse);
        public void Interact(EntityId guest, EntityId host, uint offerId) => inner.Interact(guest, host, offerId);
        public void Loot(EntityId guest, EntityId host) => inner.Loot(guest, host);
        public bool PickupMovesAvailable => inner.PickupMovesAvailable;
        public void Move(EntityId from, ulong slot, EntityId to, int count, bool asPickup, Action<MoveAnswer> done, Action<IReadOnlyList<MovedGear>>? moved = null) =>
            inner.Move(from, slot, to, count, asPickup, done, moved);
    }

    private sealed class IdleBlastWorld : IBlastWorld
    {
        public CellBox BoxAround(WorldPosition at, double half) => default;
        public Voxel[]? Read(CellBox box) => [];
        public string? MaterialsMissing() => null;
        public (uint Item, int CellsPerItem)? Yield(byte material) => null;
        public void Give(EntityId player, uint item, int count, Action<int> given) { }
        public bool Drop(uint item, int count, WorldPosition at) => false;
        public BlastPlayerSession? Session(EntityId player) => null;
        public Guid? TemplateOf(EntityId entity) => null;
    }

    private sealed class TimedBenchGame(FakeGame inner, long findCostMicros, long positionCostMicros) : IGame
    {
        private readonly Dictionary<string, EntityId[]> _found = new(StringComparer.Ordinal);
        private readonly List<GamePlayer> _playersBuf = [];
        public long Micros;

        public IReadOnlyList<GamePlayer> Players()
        {
            _playersBuf.Clear();
            _playersBuf.AddRange(inner.PlayerList);
            return _playersBuf;
        }

        public IReadOnlyList<EntityId> Find(string component)
        {
            Micros += findCostMicros;
            if (!_found.TryGetValue(component, out var ids))
                _found[component] = ids = inner.Entities.Values.Where(e => e.Components.Contains(component)).Select(e => e.Id).ToArray();
            return ids;
        }

        public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) =>
            inner.Within(candidates, at, radius);

        public WorldPosition? PositionOf(EntityId entity)
        {
            Micros += positionCostMicros;
            return inner.Entities.TryGetValue(entity, out var e) ? e.Position : null;
        }
        public bool InAltarBase(WorldPosition at) => inner.InAltarBase(at);

        public Inspected? Inspect(EntityId entity) => inner.Inspect(entity);
        public long SpawnStamp(EntityId entity) => inner.SpawnStamp(entity);
        public string? TemplateName(Guid template) => inner.TemplateName(template);
        public string PickupComponent => inner.PickupComponent;
        public bool PickupItemFromTemplate => inner.PickupItemFromTemplate;
        public bool TryPickupItem(EntityId entity, out uint itemId) => inner.TryPickupItem(entity, out itemId);
        public GroundItem? PickupDetails(EntityId entity) => inner.PickupDetails(entity);
        public bool HasInventory(EntityId entity) => inner.HasInventory(entity);
        public Offer OfferOf(EntityId entity) => inner.OfferOf(entity);
        public bool IsDead(EntityId entity) => inner.IsDead(entity);
        public IReadOnlyList<ContainerSlot>? Slots(EntityId container) => inner.Slots(container);
        public int FreeSlots(EntityId player) => inner.FreeSlots(player);
        public BagRead? Bag(EntityId player) => inner.Bag(player);
        public int StackSizeWish => inner.StackSizeWish;
        public double LootAmountFactor => inner.LootAmountFactor;
        public bool SightAvailable => inner.SightAvailable;

        public SightAnswer LineOfSight(EntityId player, EntityId target, SightSample sample = SightSample.Primary, bool corpse = false) =>
            new(Sight.Visible);

        public void Interact(EntityId guest, EntityId host, uint offerId) { }
        public void Loot(EntityId guest, EntityId host) { }
        public bool PickupMovesAvailable => inner.PickupMovesAvailable;

        public void Move(EntityId from, ulong slot, EntityId to, int count, bool asPickup, Action<MoveAnswer> done,
            Action<IReadOnlyList<MovedGear>>? moved = null) => inner.Move(from, slot, to, count, asPickup, done, moved);
    }
}
