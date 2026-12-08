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
}
