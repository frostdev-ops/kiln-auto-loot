// SPDX-License-Identifier: MIT
// HTR (0.2.35): a full backpack, a carried part stack of Raw Fatty Meat, no Bones; a corpse holding Bones first and the
// meat second gave nothing. The game's loot-all stops at the first slot without room, so the meat that would top up the
// carried stack never came. Now a container is planned slot by slot while the free backpack slots are fewer than its
// slots: a slot without room (or past a carry limit) stays and the next one is still tried.
// Flint stands in for the Bones (max stack 30), plant fibre for the meat (max stack 50).
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class NoRoomSkipTests
{
    private const uint Fibre = 3, Apple = 6, Flint = 7;

    private static ItemTable Stacked() =>
        ItemTable.FromRows(Fixtures.Items().All.Select(r => r.Id switch
        {
            Fibre => r with { OriginalMaxStack = 50 },
            Apple => r with { OriginalMaxStack = 20 },
            Flint => r with { OriginalMaxStack = 30 },
            _ => r,
        }));

    private static (LoopRig Rig, FakeEntity Corpse) FullBag(int free, Action<PersonalSettings>? more = null, params BagSlot[] carried)
    {
        var rig = new LoopRig(s => { s.OpenDelay = 0; more?.Invoke(s); }, items: Stacked());
        rig.Game.BagSlots = carried.ToList();
        rig.Game.FreeSlotCount = free;
        var corpse = rig.Game.Add(LoopRig.Corpse, 3, [LootLoop.InventoryComponent]);
        corpse.Slots = [new ContainerSlot(10, Flint, 4), new ContainerSlot(11, Fibre, 5)];
        return (rig, corpse);
    }

    private static List<string> LootLines(LoopRig rig) => rig.KeyLines.Where(l => l.StartsWith("loot: ", StringComparison.Ordinal)).ToList();

    [Fact]
    public void A_full_bag_skips_the_slot_without_room_and_tops_up_the_carried_stack_from_the_next()
    {
        var (rig, _) = FullBag(0, null, new BagSlot(Fibre, 20, true));
        rig.ScanAfter(100);
        Assert.Empty(rig.Game.Loots);                         // never the loot-all: it would stop at the flint
        var move = Assert.Single(rig.Game.Moves);
        Assert.Equal(11ul, move.Slot);                        // the fibre tops up the carried stack
        Assert.Equal(0, Assert.Single(rig.Game.MoveCounts));  // the whole slot: 20 + 5 fits in 50
        Assert.True(rig.Loop.Counters.NoRoom > 0);
        var line = Assert.Single(LootLines(rig));             // the flint is named as left for no room
        Assert.Contains("no room in your bag", line);
    }

    [Fact]
    public void A_full_bag_tops_up_only_as_much_as_the_carried_stack_holds()
    {
        var (rig, _) = FullBag(0, null, new BagSlot(Fibre, 47, true));
        rig.ScanAfter(100);
        var move = Assert.Single(rig.Game.Moves);
        Assert.Equal(11ul, move.Slot);
        Assert.Equal(3, Assert.Single(rig.Game.MoveCounts));  // room for 3 of the 5
    }

    [Fact]
    public void A_full_bag_with_nothing_that_fits_takes_nothing_and_leaves_the_corpse()
    {
        var (rig, _) = FullBag(0);
        rig.ScanFor(1000);
        Assert.Empty(rig.Game.Loots);
        Assert.Empty(rig.Game.Moves);
        Assert.True(rig.Loop.Counters.NoRoom > 0);
    }

    [Fact]
    public void A_full_bag_whose_carried_stacks_hold_every_slot_still_gets_the_loot_all()
    {
        var (rig, _) = FullBag(0, null, new BagSlot(Flint, 10, true), new BagSlot(Fibre, 10, true));
        rig.ScanAfter(100);
        Assert.Single(rig.Game.Loots);
        Assert.Empty(rig.Game.Moves);
    }

    [Fact]
    public void One_free_slot_goes_to_the_first_new_stack_and_the_top_up_still_follows()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0, items: Stacked());
        rig.Game.BagSlots = [new BagSlot(Fibre, 20, true)];
        rig.Game.FreeSlotCount = 1;
        var corpse = rig.Game.Add(LoopRig.Corpse, 3, [LootLoop.InventoryComponent]);
        corpse.Slots = [new ContainerSlot(10, Flint, 4), new ContainerSlot(11, Apple, 2), new ContainerSlot(12, Fibre, 5)];
        rig.ScanAfter(100);
        Assert.Empty(rig.Game.Loots);
        Assert.Equal([10ul, 12ul], rig.Game.Moves.Select(m => m.Slot));   // the apple has no slot left: it stays
    }

    [Fact]
    public void A_full_bag_under_a_carry_limit_skips_the_slot_without_room_and_tops_up_the_next()
    {
        // a carry limit is on (it names the fibre, not reached): before, nothing stopped the flint, so the loot-all went
        var (rig, _) = FullBag(0, s => s.CarryLimits = "=Plant Fiber:100", new BagSlot(Fibre, 20, true));
        rig.ScanAfter(100);
        Assert.Empty(rig.Game.Loots);
        var move = Assert.Single(rig.Game.Moves);
        Assert.Equal(11ul, move.Slot);
        Assert.True(rig.Loop.Counters.NoRoom > 0);
        // only a carry limit is on, so it is the bag itself that has no room for the flint
        Assert.Contains("no room in your bag", Assert.Single(LootLines(rig)));
    }

    [Fact]
    public void A_full_bag_skips_a_slot_at_its_carry_limit_and_tops_up_the_next()
    {
        // the flint is at its carry limit, the fibre tops up its carried stack
        var (rig, _) = FullBag(0, s => s.CarryLimits = "=Flint:10", new BagSlot(Flint, 10, false), new BagSlot(Fibre, 20, true));
        rig.ScanAfter(100);
        Assert.Empty(rig.Game.Loots);
        var move = Assert.Single(rig.Game.Moves);
        Assert.Equal(11ul, move.Slot);
        Assert.True(rig.Loop.Counters.CarryLimited > 0);
        Assert.Contains("your carry limit", Assert.Single(LootLines(rig)));
    }

    [Fact]
    public void A_chest_in_a_full_bag_also_skips_the_slot_without_room()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0, items: Stacked());
        rig.Game.BagSlots = [new BagSlot(Fibre, 20, true)];
        rig.Game.FreeSlotCount = 0;
        var chest = rig.Game.Add(LoopRig.Chest, 3, [LootLoop.InventoryComponent]);
        chest.Slots = [new ContainerSlot(10, Flint, 4), new ContainerSlot(11, Fibre, 5)];
        rig.ScanAfter(100);
        Assert.Empty(rig.Game.Loots);
        Assert.Equal(11ul, Assert.Single(rig.Game.Moves).Slot);
    }

    [Fact]
    public void A_room_rule_names_the_rule_for_a_slot_without_room()
    {
        var (rig, _) = FullBag(0, s => s.FillCarriedStacks = true, new BagSlot(Fibre, 20, true));
        rig.ScanAfter(100);
        Assert.Equal(11ul, Assert.Single(rig.Game.Moves).Slot);
        Assert.Contains("no room under your bag rules", Assert.Single(LootLines(rig)));
    }

    [Fact]
    public void A_cut_stack_without_a_bag_rule_says_the_bag_has_no_room_for_the_rest()
    {
        var (rig, _) = FullBag(0, null, new BagSlot(Fibre, 47, true));
        rig.ScanAfter(100);
        var line = Assert.Single(LootLines(rig));
        Assert.Contains("the rest of the stack, no room in your bag", line);
        Assert.DoesNotContain("bag rule", line);
    }

    [Fact]
    public void A_cut_stack_at_a_carry_limit_says_the_bag_rule()
    {
        var (rig, _) = FullBag(0, s => s.CarryLimits = "=Plant Fiber:22", new BagSlot(Fibre, 20, true));
        rig.ScanAfter(100);
        Assert.Equal(2, Assert.Single(rig.Game.MoveCounts));
        Assert.Contains("the rest of the stack, past a bag rule", Assert.Single(LootLines(rig)));
    }

    [Fact]
    public void A_full_bag_whose_only_room_is_on_the_action_bar_still_gets_the_loot_all()
    {
        // Items.Move does not top up the action bar; the game's loot-all does: with nothing for the moves, the loot-all
        // goes as before (the game takes the fibre that leads, then stops at the flint)
        var rig = new LoopRig(s => s.OpenDelay = 0, items: Stacked());
        rig.Game.BagSlots = [new BagSlot(Fibre, 20, false, ActionBar: true)];
        rig.Game.FreeSlotCount = 0;
        var corpse = rig.Game.Add(LoopRig.Corpse, 3, [LootLoop.InventoryComponent]);
        corpse.Slots = [new ContainerSlot(11, Fibre, 5), new ContainerSlot(10, Flint, 4)];
        rig.ScanAfter(100);
        Assert.Single(rig.Game.Loots);
        Assert.Empty(rig.Game.Moves);
        Assert.Empty(LootLines(rig));
    }

    [Fact]
    public void A_full_bag_with_a_filtered_slot_never_falls_back_to_the_loot_all()
    {
        // the loot-all would take the skipped item too: with the filter keeping something only moves go
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.SkipList = "=Apple"; }, items: Stacked());
        rig.Game.BagSlots = [new BagSlot(Fibre, 20, false, ActionBar: true)];
        rig.Game.FreeSlotCount = 0;
        var corpse = rig.Game.Add(LoopRig.Corpse, 3, [LootLoop.InventoryComponent]);
        corpse.Slots = [new ContainerSlot(12, Apple, 1), new ContainerSlot(11, Fibre, 5), new ContainerSlot(10, Flint, 4)];
        rig.ScanAfter(100);
        Assert.Empty(rig.Game.Loots);
        Assert.Empty(rig.Game.Moves);
    }

    [Fact]
    public void A_full_bag_reads_the_bag_once_per_scan_for_several_corpses()
    {
        var (rig, _) = FullBag(0, null, new BagSlot(Fibre, 20, true));
        var second = rig.Game.Add(LoopRig.Corpse, 4, [LootLoop.InventoryComponent]);
        second.Slots = [new ContainerSlot(20, Flint, 4), new ContainerSlot(21, Fibre, 5)];
        rig.ScanAfter(100);
        // both corpses planned against the one bag: the first takes the fibre's room down to 25, the second still fits
        Assert.Equal([11ul, 21ul], rig.Game.Moves.Select(m => m.Slot).Order());
        Assert.Equal(1, rig.Game.BagReads);
    }

    [Fact]
    public void With_free_slots_for_every_slot_the_loot_all_goes_as_before()
    {
        var (rig, _) = FullBag(5);
        rig.ScanAfter(100);
        Assert.Single(rig.Game.Loots);
        Assert.Empty(rig.Game.Moves);
    }

    [Fact]
    public void Physical_room_caps_the_allowance_without_a_bag_rule()
    {
        var bag = new Bag([new BagSlot(Fibre, 45, true)], 0, i => i == Fibre ? 50 : 30);
        var s = new PersonalSettings();
        Assert.Equal(int.MaxValue, BagRules.Allowance(Flint, s, bag, new CarryLimits("", Fixtures.Items()), out _));
        Assert.Equal(0, BagRules.Allowance(Flint, s, bag, new CarryLimits("", Fixtures.Items()), out var why, physical: true));
        Assert.Equal(BagRefusal.NoRoom, why);
        Assert.Equal(5, BagRules.Allowance(Fibre, s, bag, new CarryLimits("", Fixtures.Items()), out _, physical: true));
        Assert.Equal(int.MaxValue, BagRules.Allowance(Flint, s, new Bag([], -1, _ => 30), new CarryLimits("", Fixtures.Items()), out _, physical: true));
    }
}
