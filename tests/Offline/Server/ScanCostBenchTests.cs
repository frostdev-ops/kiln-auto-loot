// SPDX-License-Identifier: MIT
// What a scan costs the server step in a big world over a long session (HadToRegister 2026-12-02, 0.2.20 hosted: Auto
// Loot the heaviest mod in kiln.log's stats, 1-3 ms a step on average, with more gen0 collections while it looted).
// The fake world's own calls cost nothing here (a cached Find, a dictionary position), so the wall time and the bytes
// are the mod's own managed work: the per-candidate turns, the closures and the lists a scan used to make. The numbers
// go to the test output; the bounds are well above what the mod needs now and far below what 0.2.21 needed.
using System.Diagnostics;
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class ScanCostBenchTests(ITestOutputHelper output)
{
    private static readonly string[][] Lists =
        [[LootLoop.PickupComponent], [LootLoop.OfferComponent], [LootLoop.InventoryComponent], [LootLoop.LootMarkerComponent]];

    /// <summary>A world of <paramref name="far"/> candidates spread over 4 km (HTR's world had 22-26k entities, the four
    /// lists a few thousand each), <paramref name="near"/> things around the player.</summary>
    private static (LootLoop Loop, BenchGame Game, FakeClock Clock, LoopRig Rig) World(int far, int near)
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        for (var i = 0; i < far; i++) rig.Game.Add(LoopRig.Unknown, 100 + (i * 7919L) % 4000, Lists[i % 4]);
        for (var i = 0; i < near; i++)
            rig.Game.Add(i % 2 == 0 ? LoopRig.Unknown : LoopRig.Twig, 1 + i % 15, i % 2 == 0 ? Lists[i % 4] : [], pickupItem: 1);
        var game = new BenchGame(rig.Game);
        var loop = new LootLoop(game, rig.Clock, rig.Data, (_, _) => { }, _ => { }, () => 0);
        loop.Configure(new ServerSettings());
        loop.SetPersonal(rig.Player, new PersonalSettings { OpenDelay = 0 });
        return (loop, game, rig.Clock, rig);
    }

    /// <summary>Runs <paramref name="scans"/> whole scans through the budgeted step (16 ms server steps), with the
    /// player walking and things appearing and going near them (a long session's churn); returns the wall time and the
    /// bytes this thread allocated per scan over the last <paramref name="measured"/>.</summary>
    private static (double MicrosPerScan, double BytesPerScan, double MicrosPerStep) Run(LootLoop loop, BenchGame game, FakeClock clock,
        LoopRig rig, int scans, int measured)
    {
        long bytes = 0, ticks = 0, steps = 0;
        var done = 0;
        var churn = new List<FakeEntity>();
        while (done < scans)
        {
            var before = loop.Counters.ScanCount;
            var measuring = done >= scans - measured;
            var b0 = GC.GetAllocatedBytesForCurrentThread();
            var t0 = Stopwatch.GetTimestamp();
            clock.NowMs += 16;
            loop.Step();
            var t1 = Stopwatch.GetTimestamp();
            var b1 = GC.GetAllocatedBytesForCurrentThread();
            if (measuring)
            {
                ticks += t1 - t0;
                bytes += b1 - b0;
                steps++;
            }
            if (loop.Counters.ScanCount == before) continue;
            done++;
            if (done % 10 != 0) continue;
            // every second: the player walks on, a few things come and go around them (drops, corpses, regrowth)
            var p = rig.Game.PlayerList[0];
            rig.Game.PlayerList[0] = p with { Position = new WorldPosition(p.Position.X + 0.5, 0, 0) };
            foreach (var gone in churn.Take(4).ToList())
            {
                rig.Game.Remove(gone);
                churn.Remove(gone);
            }
            for (var i = 0; i < 4; i++)
                churn.Add(rig.Game.Add(LoopRig.Unknown, p.Position.X + 2 + i, Lists[i % 4], pickupItem: 1));
            game.Changed();
        }
        var micros = ticks * 1_000_000.0 / Stopwatch.Frequency;
        return (micros / measured, (double)bytes / measured, micros / Math.Max(1, steps));
    }

    [Fact]
    public void A_scan_of_12000_candidates_over_a_long_session_allocates_little_and_stays_cheap()
    {
        var (loop, game, clock, rig) = World(12_000, 60);
        var (perScan, bytesPerScan, perStep) = Run(loop, game, clock, rig, scans: 3_000, measured: 1_000);
        output.WriteLine($"12k candidates, 60 near, 3000 scans (5 min): {perScan:0} us and {bytesPerScan / 1024:0.0} KB per scan; " +
                         $"{perStep:0} us per 16 ms step on average; {game.Finds} Find, {game.Positions} position reads");
        // 0.2.21: about 1.3 MB a scan (a closure and a boxed enumerator per candidate); about 27 KB now
        Assert.True(bytesPerScan < 64 * 1024, $"{bytesPerScan:0} bytes per scan");
        // every candidate's position is still read fresh in every scan (no far-position cache)
        Assert.True(game.Positions >= 3_000L * 12_000, $"{game.Positions} position reads");
    }
}

/// <summary>The fake world with a cached Find per component and plain position reads, so a benchmark measures the
/// mod and not the fake.</summary>
internal sealed class BenchGame(FakeGame inner) : IGame
{
    private readonly Dictionary<string, EntityId[]> _found = new(StringComparer.Ordinal);
    public long Finds, Positions;

    public void Changed() => _found.Clear();

    public IReadOnlyList<GamePlayer> Players() => inner.Players();

    public IReadOnlyList<EntityId> Find(string component)
    {
        Finds++;
        if (!_found.TryGetValue(component, out var ids))
            _found[component] = ids = inner.Entities.Values.Where(e => e.Components.Contains(component)).Select(e => e.Id).ToArray();
        return ids;
    }

    public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) =>
        inner.Within(candidates, at, radius);

    public WorldPosition? PositionOf(EntityId entity)
    {
        Positions++;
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
        inner.LineOfSight(player, target, sample, corpse);

    public void Interact(EntityId guest, EntityId host, uint offerId) => inner.Interact(guest, host, offerId);
    public void Loot(EntityId guest, EntityId host) => inner.Loot(guest, host);
    public bool PickupMovesAvailable => inner.PickupMovesAvailable;

    public void Move(EntityId from, ulong slot, EntityId to, int count, bool asPickup, Action<MoveAnswer> done,
        Action<IReadOnlyList<MovedGear>>? moved = null) => inner.Move(from, slot, to, count, asPickup, done, moved);
}
