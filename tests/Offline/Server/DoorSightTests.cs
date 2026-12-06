// SPDX-License-Identifier: MIT
// 0.2.22, the owner's decision: line of sight sees doors and counts their state. Kiln 0.2.0-dev.32.12's
// VoxelSightOptions.SeeDoors (capability queries.doors): a closed door on the line hides what is behind it, an open one
// does not, and a door Kiln cannot judge (DoorStateUnknown, DoorShapeUnknown) is no answer, never visible: the target is
// left as for any check without an answer (sightUnknown=). An incomplete list of doors (DoorIndexUnavailable) is asked
// again soon, like the step's ray budget. On an older Kiln (no SeeDoors, as the 0.2.0-dev.31.35 SDK this was written
// for) line of sight is voxels only, as in 0.2.21. Since 0.2.31 these tests build on Kiln 0.2.0-dev.32.24 (the minimum
// Kiln), whose VoxelSightOptions has SeeDoors: the binding is checked against it too.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class DoorSightTests
{
    // Kiln's answers with SeeDoors (docs/kiln/services/queries.md "Doors")
    private static readonly VoxelSightResult ClosedDoor = new(true, null, false, null);
    private static readonly VoxelSightResult OpenDoor = new(true, null, true, null);   // an open door does not count
    private static readonly VoxelSightResult StateUnknown = new(false, "DoorStateUnknown", false, null);
    private static readonly VoxelSightResult ShapeUnknown = new(false, "DoorShapeUnknown", false, null);
    private static readonly VoxelSightResult IndexUnavailable = new(false, "DoorIndexUnavailable", false, null);

    [Fact]
    public void A_closed_door_blocks()
    {
        var read = KilnGame.ReadSight(ClosedDoor, doors: true);
        Assert.Equal(Sight.Hidden, read.State);
        Assert.Null(read.Obstruction);
        Assert.Equal(DoorSight.Unnamed, read.Door);   // this answer names no door (VoxelSightResult.Door is null)

        var rig = new LoopRig(s => s.OpenDelay = 0);
        var twig = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        twig.KilnSight = ClosedDoor;
        rig.ScanAfter(200);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == twig.Id);
        Assert.Equal(1, rig.Loop.Counters.SightBlocked);
        Assert.Equal(1, rig.Loop.Counters.SightDoor);
        Assert.Equal(0, rig.Loop.Counters.SightUnknown);
        Assert.Contains("sightBlocked=1 sightUnknown=0 sightDoor=1 sightDoorWait=0", rig.Loop.Counters.CountersLine());
        twig.KilnSight = OpenDoor;   // someone opens it
        rig.ScanAfter(LootLoop.SightCacheMs + 100);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
    }

    [Fact]
    public void A_closed_door_hides_a_corpse_without_the_lower_samples_and_names_the_door_in_kiln_log()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        var corpse = rig.Game.Add(LoopRig.Corpse, 3, LoopRig.OfferInv);
        corpse.Offer = Offer.None;
        corpse.Slots = [new ContainerSlot(1, 2, 3)];
        corpse.KilnSight = ClosedDoor;
        rig.ScanAfter(100);
        Assert.Empty(rig.Game.Loots);
        Assert.Equal(1, rig.Game.PrimarySightCalls);
        Assert.Equal(0, rig.Game.BodySightCalls);   // the low samples are for a voxel overhang, not a door
        Assert.Equal(1, rig.Loop.Counters.SightDoor);
        Assert.Contains(rig.KeyLines, l => l.Contains($"behind a closed door ({DoorSight.Unnamed})"));
    }

    [Fact]
    public void An_open_door_is_clear()
    {
        var read = KilnGame.ReadSight(OpenDoor, doors: true);
        Assert.Equal(Sight.Visible, read.State);
        Assert.Null(read.Door);

        var rig = new LoopRig(s => s.OpenDelay = 0);
        var twig = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        twig.KilnSight = OpenDoor;
        rig.ScanAfter(200);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
        Assert.Equal(0, rig.Loop.Counters.SightBlocked);
        Assert.Equal(0, rig.Loop.Counters.SightDoor);
    }

    [Theory]
    [InlineData("DoorStateUnknown")]
    [InlineData("DoorShapeUnknown")]
    public void An_unknown_door_means_not_visible(string reason)
    {
        var answer = reason == "DoorStateUnknown" ? StateUnknown : ShapeUnknown;
        var read = KilnGame.ReadSight(answer, doors: true);
        Assert.Equal(Sight.Unknown, read.State);
        Assert.Equal(reason, read.Reason);
        Assert.Equal(DoorSight.Unnamed, read.Door);

        // the existing "no answer" handling: left until a check answers, counted as sightUnknown=, not as a door block
        var rig = new LoopRig(s => s.OpenDelay = 0);
        var twig = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        twig.KilnSight = answer;
        rig.ScanAfter(200);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == twig.Id);
        Assert.Equal(1, rig.Loop.Counters.SightUnknown);
        Assert.Equal(0, rig.Loop.Counters.SightBlocked);
        Assert.Equal(0, rig.Loop.Counters.SightDoor);
        rig.ScanAfter(LootLoop.ScanEveryMs);   // kept as "not visible" for the cache's second
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == twig.Id);
        twig.KilnSight = OpenDoor;
        rig.ScanAfter(LootLoop.SightCacheMs + 100);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
    }

    [Fact]
    public void An_incomplete_list_of_doors_is_asked_again_in_the_next_scan()
    {
        var read = KilnGame.ReadSight(IndexUnavailable, doors: true);
        Assert.Equal(Sight.Later, read.State);
        Assert.Null(read.Door);
        Assert.True(KilnGame.AskNextStep(DoorSight.IndexUnavailable));

        var rig = new LoopRig(s => s.OpenDelay = 0);
        var twig = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        twig.KilnSight = IndexUnavailable;
        rig.ScanAfter(200);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == twig.Id);
        Assert.Equal(1, rig.Loop.Counters.SightDoorWait);
        Assert.Equal(0, rig.Loop.Counters.SightUnknown);
        twig.KilnSight = OpenDoor;
        rig.ScanAfter(LootLoop.ScanEveryMs);   // no second of "not visible" kept
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
    }

    [Fact]
    public void Kiln_32_24_has_SeeDoors_and_answers_without_a_door_read_as_before()
    {
        // 0.2.31: this test host runs Kiln 0.2.0-dev.32.24, the minimum Kiln: SeeDoors is bound and set on a copy
        Assert.True(DoorSight.Installed);
        Assert.True(DoorSight.With(null)!.SeeDoors);
        var corpse = DoorSight.With(KilnGame.CorpseSightOptions)!;
        Assert.True(corpse.SeeDoors);
        Assert.Equal(KilnGame.CorpseSightOptions.ToOffset, corpse.ToOffset);
        Assert.False(KilnGame.CorpseSightOptions.SeeDoors);
        // an older Kiln (no SeeDoors) or one that says doors do not work here: voxels only, and kiln.log says why
        Assert.Contains("line of sight: voxels only", DoorSight.Line(false, false));
        Assert.Contains("line of sight: voxels only", DoorSight.Line(true, false));
        Assert.Contains($"Kiln {DoorSight.KilnVersion} or newer", DoorSight.Line(false, false));
        // answers read without SeeDoors are 0.2.21's: no door named, no new kind of answer
        var hidden = KilnGame.ReadSight(ClosedDoor);
        Assert.Equal(Sight.Hidden, hidden.State);
        Assert.Null(hidden.Door);
        Assert.Equal(Sight.Visible, KilnGame.ReadSight(OpenDoor).State);
        Assert.Null(KilnGame.ReadSight(new VoxelSightResult(false, "NotLoaded", false, null)).Door);

        // the loop as in 0.2.21: a target behind a door Kiln does not see is visible (the voxels are clear)
        var rig = new LoopRig(s => s.OpenDelay = 0);
        var twig = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        rig.ScanAfter(200);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
        Assert.Equal(0, rig.Loop.Counters.SightDoor);
        Assert.Equal(0, rig.Loop.Counters.SightDoorWait);
    }

    [Fact]
    public void Kiln_32_24_s_own_door_answer_names_the_door()
    {
        // 0.2.31: VoxelSightResult.Door and its DisplayName, bound by reflection, read on the minimum Kiln's own types (this
        // test host's 0.2.0-dev.32.24): the name kiln.log and the near trace give a closed or unreadable door
        var gate = new DoorStateResult(new EntityId(77), DoorOpenState.Closed, null) { DisplayName = "Ancient Gate" };
        Assert.Equal("Ancient Gate", DoorSight.NameOf(ClosedDoor with { Door = gate }));
        Assert.Equal("Ancient Gate", KilnGame.ReadSight(ClosedDoor with { Door = gate }, doors: true).Door);
        var unread = gate with { State = DoorOpenState.Unknown, Reason = "StateUnreadable" };
        Assert.Equal("Ancient Gate", KilnGame.ReadSight(StateUnknown with { Door = unread }, doors: true).Door);
        // no door in the answer (DoorIndexUnavailable, or a door without a name): the plain word
        Assert.Equal(DoorSight.Unnamed, DoorSight.NameOf(ClosedDoor));
        Assert.Equal(DoorSight.Unnamed, DoorSight.NameOf(ClosedDoor with { Door = gate with { DisplayName = "" } }));
    }

    [Fact]
    public void Door_diagnostics_do_not_allocate_for_every_container_candidate()
    {
        var rig = new LoopRig();
        var enemy = rig.Game.Add(LoopRig.Enemy, 2, LoopRig.OfferInv);
        var player = new PlayerLoot(rig.Player, rig.Clock);
        Assert.True(rig.Data.Templates.TryGet(LoopRig.Enemy, out var rule));
        // Bind once, outside the measurement: a live enemy exits before sight or any diagnostic is needed.
        var visit = typeof(LootLoop).GetMethod("ContainerTarget", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .CreateDelegate<Action<PlayerLoot, GamePlayer, EntityId, ulong, TemplateRule, float, WorldPosition>>(rig.Loop);
        var gp = rig.Game.PlayerList[0];
        for (var i = 0; i < 100; i++) visit(player, gp, enemy.Id, enemy.Id.Value, rule!, 4, enemy.Position);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1_000; i++) visit(player, gp, enemy.Id, enemy.Id.Value, rule!, 4, enemy.Position);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        // The existing refusal callback captures settings, rule and verdict (40 bytes). Door-only logging must not
        // enlarge that unconditional closure with the player and key, even for candidates that never ask about sight.
        Assert.True(bytes <= 40_000, $"{bytes} bytes for 1000 candidates; expected at most 40000");
        Assert.Equal(0, rig.Game.SightCalls);
    }

    /// <summary>VoxelSightOptions with 32.12's shape (SeeDoors, init only), for the binding.</summary>
    private sealed record NewOptions
    {
        public bool SeeDoors { get; init; }
    }

    private sealed record WrongShape
    {
        public int SeeDoors { get; init; }
    }

    [Fact]
    public void SeeDoors_is_bound_only_with_its_shape_and_set_on_a_copy()
    {
        var p = DoorSight.Property(typeof(NewOptions), "SeeDoors", typeof(bool), setter: true);
        Assert.NotNull(p);
        var original = new NewOptions();
        var copy = DoorSight.Set(original with { }, p!);
        Assert.True(copy.SeeDoors);
        Assert.False(original.SeeDoors);
        Assert.Null(DoorSight.Property(typeof(WrongShape), "SeeDoors", typeof(bool), setter: true));
        // Kiln 0.2.0-dev.32.24's own VoxelSightOptions (this test host's) has it with this shape
        Assert.NotNull(DoorSight.Property(typeof(VoxelSightOptions), "SeeDoors", typeof(bool), setter: true));
    }

    [Fact]
    public void The_near_trace_names_the_door()
    {
        var lines = new List<string>();
        var (watching, sink) = (ProbeTrace.Watching, ProbeTrace.Sink);
        ProbeTrace.Watching = _ => true;
        ProbeTrace.Sink = (_, text) => lines.Add(text);
        try
        {
            var target = new EntityId(7);
            new SightTrace(default, default, new SightAnswer(Sight.Hidden, Door: "Wooden Door")).Note(target);
            new SightTrace(default, default, new SightAnswer(Sight.Unknown, Reason: "DoorShapeUnknown", Door: "Gate")).Note(target);
        }
        finally
        {
            (ProbeTrace.Watching, ProbeTrace.Sink) = (watching, sink);
        }
        Assert.Contains("blocked by a closed door (Wooden Door)", lines[0]);
        Assert.Contains("Unknown: DoorShapeUnknown at a door (Gate), not visible", lines[1]);
        Assert.Equal("Wooden Door", new SightTrace(default, default, new SightAnswer(Sight.Hidden, Door: "Wooden Door")).Door);
    }
}
