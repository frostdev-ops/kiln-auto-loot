// SPDX-License-Identifier: MIT
// Red-first performance and allocation regression tests for Smash under high candidate counts (HTR's 31k world:
// Smash.Run previously called Candidates() + Nearby.Within() unbudgeted in a single server step, causing 12-18.5 ms spikes).
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;

namespace KilnAutoLoot.Offline.Smash;

public sealed class SmashPerfTests(ITestOutputHelper output)
{
    private static readonly Guid TSmash = new("00000000-0000-0000-0000-00000000b001");
    private static readonly EntityId Player = new(1);
    private static readonly WorldPosition Origin = new(0, 0, 0);

    private static SmashTable Table() => SmashTable.Parse(new StringReader($"# test\n{TSmash}\tsmash\tA\n"));

    private sealed class TimedSmashWorld : ISmashWorld
    {
        public readonly Dictionary<EntityId, SmashTarget> Entities = new();
        public readonly List<EntityId> AllIds = [];
        public readonly List<EntityId> Hits = [];
        public long Micros, FindCostMicros = 1_200, PositionCostMicros = 2;
        public long CandidateCalls, WithinCalls, PositionCalls;
        private uint _next = 100;

        public EntityId Add(Guid template, double x, double y = 0, double z = 0)
        {
            var e = new EntityId(_next++);
            Entities[e] = new SmashTarget(e, template, 1, new WorldPosition(x, y, z), e.Value);
            AllIds.Add(e);
            return e;
        }

        public IReadOnlyList<EntityId> Candidates()
        {
            CandidateCalls++;
            Micros += 2 * FindCostMicros;   // CheckPlayerInRange + RandomLootOnDestroy
            return AllIds;
        }

        public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius)
        {
            WithinCalls++;
            var list = new List<(EntityId Id, double D)>();
            foreach (var e in candidates)
            {
                if (PositionOf(e) is not { } p) continue;
                var d = p.DistanceTo(at);
                if (d <= radius) list.Add((e, d));
            }
            list.Sort((a, b) => a.D.CompareTo(b.D));
            return list.ConvertAll(x => x.Id);
        }

        public SmashTarget? Inspect(EntityId entity) => Entities.TryGetValue(entity, out var t) ? t : null;
        public long SpawnStamp(EntityId entity) => Entities.TryGetValue(entity, out var t) ? t.Stamp : 0;

        public WorldPosition? PositionOf(EntityId entity)
        {
            PositionCalls++;
            Micros += PositionCostMicros;
            return Entities.TryGetValue(entity, out var t) ? t.Position : null;
        }

        public bool InSaveZone(EntityId player) => false;
        public bool NearBuildZone(EntityId player) => false;

        public void Hit(EntityId player, in SmashTarget target, SmashKind kind)
        {
            Hits.Add(target.Entity);
            Entities.Remove(target.Entity);
        }

        public bool SightAvailable => false;
        public Sight LineOfSight(EntityId player, EntityId target, double toHeight) => Sight.Visible;
    }

    [Fact]
    public void High_candidate_world_slices_smash_discovery_within_step_budget_with_low_allocations()
    {
        var world = new TimedSmashWorld();
        for (var i = 0; i < 12_000; i++) world.Add(TSmash, 100 + (i * 7919L) % 4000);
        var near = new List<EntityId>();
        for (var i = 0; i < 4; i++) near.Add(world.Add(TSmash, 1.5 + i * 0.5));

        long now = 1_000;
        var smash = new global::KilnAutoLoot.Server.Smash(null!, world, () => now, Table, () => world.Micros);
        var settings = new PersonalSettings { Radius = 15f, Smash = true };
        var limits = new ServerLimits();

        // Warm up 1 pass
        for (var step = 0; step < 64; step++)
        {
            now += 16;
            smash.BeginStep(1);
            if (step % 62 == 0) smash.Run(Player, Origin, settings, limits);
            else if (smash.Pending(Player)) smash.Resume(Player, Origin, settings, limits);
        }
        world.Hits.Clear();
        for (var i = 0; i < 4; i++) near[i] = world.Add(TSmash, 1.5 + i * 0.5);

        long worstStep = 0;
        long bytes = 0;
        const int totalSteps = 188;   // 3 seconds at 60 Hz
        for (var step = 0; step < totalSteps; step++)
        {
            now += 16;
            var m0 = world.Micros;
            var b0 = GC.GetAllocatedBytesForCurrentThread();
            smash.BeginStep(1);
            if (step % 62 == 0) smash.Run(Player, Origin, settings, limits);
            else if (smash.Pending(Player)) smash.Resume(Player, Origin, settings, limits);
            var b1 = GC.GetAllocatedBytesForCurrentThread();
            var spent = world.Micros - m0;
            bytes += b1 - b0;
            if (spent > worstStep) worstStep = spent;
        }

        double bytesPerStep = (double)bytes / totalSteps;
        output.WriteLine($"12k smash candidates (3s): worst step {worstStep} us, {bytesPerStep:0} bytes/step avg, total {bytes} bytes, hits={world.Hits.Count}");
        Assert.Equal(4, world.Hits.Count);
        var runBudget = global::KilnAutoLoot.Server.Smash.RunBudgetMicros;
        Assert.True(worstStep <= runBudget + 2 * world.FindCostMicros + 100,
            $"worst smash step spent {worstStep} us (budget {runBudget})");
        Assert.True(bytesPerStep < 128, $"allocated {bytesPerStep:0} bytes/step ({bytes} total over {totalSteps} steps)");
    }

    private sealed class SharedListSmashWorld : ISmashWorld
    {
        public readonly Dictionary<EntityId, SmashTarget> Entities = new();
        public readonly List<EntityId> Backing = [];
        public readonly List<EntityId> SharedCandidates = [];
        public readonly List<EntityId> Hits = [];
        public bool SaveZone;
        public long Micros, PositionCostMicros = 2, InspectCostMicros;
        private uint _next = 100;

        public EntityId Add(Guid template, double x)
        {
            var e = new EntityId(_next++);
            Entities[e] = new SmashTarget(e, template, 1, new WorldPosition(x, 0, 0), e.Value);
            Backing.Add(e);
            return e;
        }

        public EntityId InsertAt(int index, Guid template, double x)
        {
            var e = new EntityId(_next++);
            Entities[e] = new SmashTarget(e, template, 1, new WorldPosition(x, 0, 0), e.Value);
            Backing.Insert(index, e);
            return e;
        }

        public IReadOnlyList<EntityId> Candidates()
        {
            // Mirrors KilnSmashWorld._all: clears and refills one shared list on each call.
            SharedCandidates.Clear();
            SharedCandidates.AddRange(Backing);
            return SharedCandidates;
        }

        public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) => [];
        public SmashTarget? Inspect(EntityId entity)
        {
            Micros += InspectCostMicros;
            return Entities.TryGetValue(entity, out var t) ? t : null;
        }
        public long SpawnStamp(EntityId entity) => Entities.TryGetValue(entity, out var t) ? t.Stamp : 0;
        public WorldPosition? PositionOf(EntityId entity)
        {
            Micros += PositionCostMicros;
            return Entities.TryGetValue(entity, out var t) ? t.Position : null;
        }
        public bool InSaveZone(EntityId player) => SaveZone;
        public bool NearBuildZone(EntityId player) => false;
        public void Hit(EntityId player, in SmashTarget target, SmashKind kind) => Hits.Add(target.Entity);
        public bool SightAvailable => false;
        public Sight LineOfSight(EntityId player, EntityId target, double toHeight) => Sight.Visible;
    }

    [Fact]
    public void Sliced_candidate_discovery_does_not_alias_reused_candidate_list_across_players()
    {
        var world = new SharedListSmashWorld();
        for (var i = 0; i < 2500; i++) world.Add(TSmash, 200 + i);
        // Placed at index 1500 (inside first 2000-step slice); later shifted past 2000 when Candidates() refills.
        var near = world.InsertAt(1500, TSmash, 2.0);
        var p1 = new EntityId(1);
        var p2 = new EntityId(2);
        long now = 1_000;
        var smash = new global::KilnAutoLoot.Server.Smash(null!, world, () => now, Table, () => world.Micros);
        var settings = new PersonalSettings { Radius = 15f, Smash = true };
        var limits = new ServerLimits();

        smash.BeginStep(2);
        smash.Run(p1, Origin, settings, limits);
        Assert.True(smash.Pending(p1));
        Assert.Empty(world.Hits);

        // Advance past CandidateCacheMs and shift Backing so near moves past p1's ScanAt index when p2 calls Candidates().
        now += global::KilnAutoLoot.Server.Smash.CandidateCacheMs + 10;
        for (var i = 0; i < 700; i++) world.InsertAt(0, TSmash, 500 + i);
        smash.BeginStep(2);
        smash.Run(p2, new WorldPosition(1000, 0, 0), settings, limits);

        for (var i = 0; i < 10 && smash.Pending(p1); i++)
        {
            now += 16;
            smash.BeginStep(2);
            smash.Resume(p1, Origin, settings, limits);
        }

        Assert.Single(world.Hits, h => h == near);
    }

    [Fact]
    public void Sliced_candidate_discovery_does_not_skip_targets_shifted_left_in_reused_list()
    {
        var world = new SharedListSmashWorld();
        for (var i = 0; i < 2500; i++) world.Add(TSmash, 200 + i);
        // Placed at index 2200 (after first 2000-step slice); later shifted below 2000 when earlier entities despawn.
        var near = world.InsertAt(2200, TSmash, 2.0);
        var p1 = new EntityId(1);
        var p2 = new EntityId(2);
        long now = 1_000;
        var smash = new global::KilnAutoLoot.Server.Smash(null!, world, () => now, Table, () => world.Micros);
        var settings = new PersonalSettings { Radius = 15f, Smash = true };
        var limits = new ServerLimits();

        smash.BeginStep(2);
        smash.Run(p1, Origin, settings, limits);
        Assert.True(smash.Pending(p1));

        now += global::KilnAutoLoot.Server.Smash.CandidateCacheMs + 10;
        for (var i = 0; i < 500; i++)
        {
            var gone = world.Backing[0];
            world.Backing.RemoveAt(0);
            world.Entities.Remove(gone);
        }
        smash.BeginStep(2);
        smash.Run(p2, new WorldPosition(1000, 0, 0), settings, limits);

        for (var i = 0; i < 10 && smash.Pending(p1); i++)
        {
            now += 16;
            smash.BeginStep(2);
            smash.Resume(p1, Origin, settings, limits);
        }

        Assert.Single(world.Hits, h => h == near);
    }

    [Fact]
    public void Smash_step_budget_defers_target_inspection_when_scanning_or_prior_player_used_budget()
    {
        // Case A: single player whose scanning finishes right at RunBudgetMicros must not pile an expensive Inspect on top.
        var world = new TimedSmashWorld { FindCostMicros = 0, PositionCostMicros = 2 };
        for (var i = 0; i < 1999; i++) world.Add(TSmash, 200 + i);
        world.Add(TSmash, 2.0);   // 2000th candidate: scan finishes at exactly 4000 us
        long now = 1_000;
        var smash = new global::KilnAutoLoot.Server.Smash(null!, world, () => now, Table, () => world.Micros);
        var settings = new PersonalSettings { Radius = 15f, Smash = true };
        var limits = new ServerLimits();

        var m0 = world.Micros;
        smash.BeginStep(1);
        smash.Run(Player, Origin, settings, limits);
        var firstSpent = world.Micros - m0;
        // Simulate expensive Inspect only if it ran in step 1 vs step 2 by checking Hits was deferred (budget already 4000 us).
        Assert.Equal(global::KilnAutoLoot.Server.Smash.RunBudgetMicros, firstSpent);
        Assert.Empty(world.Hits);
        Assert.True(smash.Pending(Player));

        now += 16;
        smash.BeginStep(1);
        smash.Resume(Player, Origin, settings, limits);
        Assert.Single(world.Hits);

        // Case B: player 1 spends RunBudgetMicros in the step; player 2 (pending at target phase) must wait for next step.
        var p1 = new EntityId(1);
        var p2 = new EntityId(2);
        var wB = new SharedListSmashWorld { PositionCostMicros = 0, InspectCostMicros = 4_000 };
        wB.Add(Guid.NewGuid(), 1001.0);
        var target2 = wB.Add(TSmash, 1002.0);
        for (var i = 0; i < 2000; i++) wB.Add(TSmash, -200 - i);
        var sB = new global::KilnAutoLoot.Server.Smash(null!, wB, () => now, Table, () => wB.Micros);

        sB.BeginStep(1);
        sB.Run(p2, new WorldPosition(1000, 0, 0), settings, limits);   // inspects unknown (4000 us), pauses before target2
        Assert.True(sB.Pending(p2));
        Assert.Empty(wB.Hits);

        // Now p1 scans 2000 candidates at PositionCostMicros=2 (4000 us), then p2 resumes in the SAME step.
        wB.PositionCostMicros = 2;
        now += 16;
        var beforeStep = wB.Micros;
        sB.BeginStep(2);
        sB.Run(p1, Origin, settings, limits);
        sB.Resume(p2, new WorldPosition(1000, 0, 0), settings, limits);
        var stepSpent = wB.Micros - beforeStep;
        var budget = global::KilnAutoLoot.Server.Smash.RunBudgetMicros;
        Assert.True(stepSpent <= budget + 100,
            $"p1 + p2 spent {stepSpent} us in one step (budget {budget})");
        Assert.DoesNotContain(target2, wB.Hits);
    }

    [Fact]
    public void Entering_save_zone_mid_scanning_stops_pass_without_hitting_anything()
    {
        var world = new SharedListSmashWorld();
        for (var i = 0; i < 2500; i++) world.Add(TSmash, 200 + i);
        world.Add(TSmash, 2.0);   // near target at index 2500 (not reached in step 1)
        long now = 1_000;
        var smash = new global::KilnAutoLoot.Server.Smash(null!, world, () => now, Table, () => world.Micros);
        var settings = new PersonalSettings { Radius = 15f, Smash = true };
        var limits = new ServerLimits();

        smash.BeginStep(1);
        smash.Run(Player, Origin, settings, limits);
        Assert.True(smash.Pending(Player));

        world.SaveZone = true;
        now += 16;
        smash.BeginStep(1);
        smash.Resume(Player, Origin, settings, limits);
        Assert.False(smash.Pending(Player));
        Assert.Empty(world.Hits);
    }
}
