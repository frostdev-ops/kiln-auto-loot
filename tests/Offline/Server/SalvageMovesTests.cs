// SPDX-License-Identifier: MIT
// 0.2.0's rules never saw the gear Auto Loot itself takes out of corpses and chests: those come over as Kiln moves of
// the slot, which raise no pickup event. The loop now reports the gear each of its moves brought, and where it landed.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class SalvageMovesTests
{
    [Fact]
    public void A_slot_move_from_a_container_reports_the_item_entities_it_brought()
    {
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.CarryLimits = "=Flint:3"; });   // a readable pile under a bag rule: slot moves
        var taken = new List<GearMove>();
        rig.Loop.Moved = taken.Add;
        var bones = rig.Game.Add(LoopRig.Bones, 3, [LootLoop.InventoryComponent]);
        bones.Slots = [new ContainerSlot(11, 7, 5)];
        rig.ScanAfter(100);
        var move = Assert.Single(rig.Game.Moves);
        var gear = new MovedGear(new EntityId(777), 7, 0x2_0000_0500);
        move.Moved!([gear]);
        move.Done(MoveOutcome.Done);
        var t = Assert.Single(taken);
        Assert.Equal((rig.Player, bones.Id), (t.Player, t.Source));
        Assert.Equal([gear], t.Gear);
    }

    [Fact]
    public void A_move_that_brought_no_item_entity_reports_nothing()
    {
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.CarryLimits = "=Flint:3"; });   // a readable pile under a bag rule: slot moves
        var calls = 0;
        rig.Loop.Moved = _ => calls++;
        var bones = rig.Game.Add(LoopRig.Bones, 3, [LootLoop.InventoryComponent]);
        bones.Slots = [new ContainerSlot(11, 7, 5)];
        rig.ScanAfter(100);
        var move = Assert.Single(rig.Game.Moves);
        move.Moved!([]);
        move.Done(MoveOutcome.Done);
        Assert.Equal(0, calls);
    }

    // ---------------------------------------------------------------- 0.2.21 review

    private const uint Flint = 7, Sword = 9;

    private static LoopRig GearRig() =>
        new(s => { s.OpenDelay = 0; s.CarryLimits = "=Flint:3"; }, items: BagRulesTests.GearItems());   // slot moves

    [Fact]
    public void The_move_carries_what_the_source_was_when_it_was_sent()
    {
        var rig = GearRig();
        var taken = new List<GearMove>();
        rig.Loop.Moved = taken.Add;
        var chest = rig.Game.Add(LoopRig.Chest, 3, [LootLoop.InventoryComponent]);
        chest.Slots = [new ContainerSlot(11, Flint, 5), new ContainerSlot(12, Sword, 1, 2)];
        rig.ScanAfter(100);
        Assert.Equal(2, rig.Game.Moves.Count);
        var sword = rig.Game.Moves[1];
        rig.Game.Remove(chest);   // the chest is gone by the answer: on an older Kiln no notice says what it was
        var gear = new MovedGear(new EntityId(777), Sword, 0x2_0000_0500, 5);
        sword.Moved!([gear]);
        sword.Done(MoveOutcome.Done);
        var m = Assert.Single(taken);
        Assert.Equal((rig.Player, chest.Id, true), (m.Player, m.Source, m.WorldLoot));
        Assert.Equal([gear], m.Gear);
    }

    [Fact]
    public void The_move_carries_the_salvage_history_mark_from_when_it_was_sent()
    {
        // Kiln may run the move in the step it was sent; its items-received event (a sighting: the mark moves on) comes
        // before its answer
        var rig = GearRig();
        var taken = new List<GearMove>();
        rig.Loop.Moved = taken.Add;
        ulong mark = 41;
        rig.Loop.SalvageMark = () => mark;
        var chest = rig.Game.Add(LoopRig.Chest, 3, [LootLoop.InventoryComponent]);
        chest.Slots = [new ContainerSlot(11, Flint, 5), new ContainerSlot(12, Sword, 1, 2)];
        rig.ScanAfter(100);
        var sword = rig.Game.Moves[1];
        mark = 42;                                                  // the move's own event, before its answer
        sword.Moved!([new MovedGear(new EntityId(777), Sword, 0x2_0000_0500, 5)]);
        sword.Done(MoveOutcome.Done);
        Assert.Equal(41ul, Assert.Single(taken).Before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_late_ledger_for_a_player_who_left_or_a_world_that_stopped_reports_nothing(bool worldStopped)
    {
        var rig = GearRig();
        var calls = 0;
        rig.Loop.Moved = _ => calls++;
        var chest = rig.Game.Add(LoopRig.Chest, 3, [LootLoop.InventoryComponent]);
        chest.Slots = [new ContainerSlot(11, Flint, 5), new ContainerSlot(12, Sword, 1, 2)];
        rig.ScanAfter(100);
        var sword = rig.Game.Moves[1];
        if (worldStopped) rig.Loop.Reset();
        else rig.Loop.Leave(rig.Player);
        rig.Loop.Join(rig.Player);   // the same player, a new session
        sword.Moved!([new MovedGear(new EntityId(777), Sword, 0x2_0000_0500, 5)]);
        sword.Done(MoveOutcome.Done);
        Assert.Equal(0, calls);
    }
}
