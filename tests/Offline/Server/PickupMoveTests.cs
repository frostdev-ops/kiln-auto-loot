// SPDX-License-Identifier: MIT
// 0.2.21: where Kiln has moves like a pickup (MoveOptions.AsPickup, Kiln 0.2.0-dev.32.11 or newer), every stack the
// slot filter lets through moves into the player like a pickup, gear or not, so Loot Leveler and other pickup handlers
// see what Auto Loot takes out of a chest; on an older Kiln a plain move, as before. The skip and only lists, quest
// items, the rarity floor and the bag rules decide what moves and how much, as before.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class PickupMoveTests
{
    private static readonly string[] Inv = [LootLoop.InventoryComponent];
    private const uint Twigs = 1, Stone = 2, QuestKey = 4, Flint = 7, Sword = 9, Ring = 10;

    private static LoopRig Rig(bool pickupMoves, Action<PersonalSettings> settings)
    {
        var rig = new LoopRig(s => { s.OpenDelay = 0; settings(s); }, quest: [QuestKey], items: BagRulesTests.GearItems());
        rig.Game.PickupMoves = pickupMoves;
        return rig;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Every_stack_let_through_moves_like_a_pickup_only_where_Kiln_has_it(bool pickupMoves)
    {
        // the skipped twigs, the quest key and the common sword below the rarity floor stay; the epic sword, the stone
        // and the rare ring move, each the same way
        var rig = Rig(pickupMoves, s => { s.SkipList = "=Material_T1_Twigs"; s.MinGearRarity = GearRarity.Uncommon; });
        var chest = rig.Game.Add(LoopRig.Chest, 4, Inv);
        chest.Slots =
        [
            new ContainerSlot(10, Twigs, 5), new ContainerSlot(11, Sword, 1, 0), new ContainerSlot(12, Sword, 1, 3),
            new ContainerSlot(13, Stone, 5), new ContainerSlot(14, QuestKey, 1), new ContainerSlot(15, Ring, 1, 2),
        ];
        rig.ScanAfter(100);
        Assert.Empty(rig.Game.Loots);
        Assert.Equal([12ul, 13ul, 15ul], rig.Game.Moves.Select(m => m.Slot).ToArray());
        Assert.All(rig.Game.Moves, m => Assert.Equal((chest.Id, rig.Player), (m.From, m.To)));
        Assert.Equal([pickupMoves, pickupMoves, pickupMoves], rig.Game.MovePickups);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Part_of_a_stack_under_a_bag_rule_moves_like_a_pickup_too(bool pickupMoves)
    {
        var rig = Rig(pickupMoves, s => s.CarryLimits = "=Flint:3");
        var chest = rig.Game.Add(LoopRig.Chest, 4, Inv);
        chest.Slots = [new ContainerSlot(11, Flint, 5), new ContainerSlot(12, Sword, 1, 2)];
        rig.ScanAfter(100);
        Assert.Equal([11ul, 12ul], rig.Game.Moves.Select(m => m.Slot).ToArray());
        Assert.Equal([3, 0], rig.Game.MoveCounts);   // 3 of the 5 flint, the whole sword
        Assert.Equal([pickupMoves, pickupMoves], rig.Game.MovePickups);
    }

    [Fact]
    public void A_retry_after_Kiln_lowered_the_capability_goes_plain()
    {
        var rig = Rig(true, s => s.SkipList = "=Material_T1_Twigs");
        var chest = rig.Game.Add(LoopRig.Chest, 4, Inv);
        chest.Slots = [new ContainerSlot(10, Twigs, 5), new ContainerSlot(11, Stone, 5)];
        rig.ScanAfter(100);
        Assert.Equal([true], rig.Game.MovePickups);
        rig.Game.PickupMoves = false;
        rig.Game.Moves[0].Done(MoveOutcome.Failed);
        rig.ScanFor(LootLoop.MoveRetryMs + 200);
        Assert.Equal([true, false], rig.Game.MovePickups);   // read again for each container take
    }

    [Fact]
    public void A_chest_that_gives_everything_still_goes_by_the_game_s_own_loot_all()
    {
        var rig = Rig(true, _ => { });
        var chest = rig.Game.Add(LoopRig.Chest, 4, Inv);
        chest.Slots = [new ContainerSlot(11, Sword, 1, 2), new ContainerSlot(12, Stone, 5)];
        rig.ScanAfter(100);
        Assert.Equal([chest.Id], rig.Game.Loots.Select(l => l.Host).ToArray());
        Assert.Empty(rig.Game.Moves);
    }

    [Fact]
    public void Kiln_gets_AsPickup_only_for_a_move_into_a_player()
    {
        Assert.Equal(16, (int)PickupMoves.AsPickup);   // Kiln's MoveOptions.AsPickup (0.2.0-dev.32.11)
        Assert.Equal(MoveOptions.AsPickup, PickupMoves.AsPickup);   // 0.2.31: the minimum Kiln (32.24, this test host's) has it
        Assert.Equal("items.move.pickup", PickupMoves.Capability);
        Assert.Equal(PickupMoves.AsPickup, PickupMoves.Options(true, new EntityId(1)));
        Assert.Equal(MoveOptions.None, PickupMoves.Options(false, new EntityId(1)));
        Assert.Equal(MoveOptions.None, PickupMoves.Options(true, new EntityId(5000)));   // a chest: never a pickup's receiver
        Assert.Equal(MoveOptions.None, PickupMoves.Options(true, EntityId.None));
    }

    [Fact]
    public void A_committed_move_names_its_gear_and_the_slot_it_landed_in()
    {
        const ulong landed = 0x3_0000_0500;   // the player's inventory 0x500, index 3
        var result = new MoveResult(ItemsStatus.Done, MoveKind.Stack, new EntityId(100), new EntityId(1), 1, 1, 1,
            [
                new MoveChange(new SlotId(11), new SlotId(landed), new ItemId(Sword), 1, new EntityId(4967)),
                new MoveChange(new SlotId(12), new SlotId(0x4_0000_0500), new ItemId(Stone), 5, EntityId.None),   // no gear
                new MoveChange(new SlotId(13), new SlotId(0x5_0000_0500), new ItemId(Ring), 0, new EntityId(4968)),   // nothing moved
            ],
            "", 0, false, 1, false);
        Assert.Equal([new MovedGear(new EntityId(4967), Sword, landed)], KilnGame.GearOf(result));
        Assert.Empty(KilnGame.GearOf(result with { DryRun = true }));
        Assert.Empty(KilnGame.GearOf(result with { Status = ItemsStatus.NoRoom }));
    }

    [Fact]
    public void Kiln_s_log_line_says_how_slot_moves_go()
    {
        Assert.Contains("like a pickup", PickupMoves.Line(true));
        Assert.Contains("Loot Leveler", PickupMoves.Line(true));
        Assert.Contains("0.2.0-dev.32.11", PickupMoves.Line(false));
    }

    // ---------------------------------------------------------------- gather focus: the hand take's own arrival

    [Fact]
    public void A_chest_move_of_the_same_item_does_not_confirm_a_pending_hand_take()
    {
        var rig = Rig(true, _ => { });
        var twig = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: Twigs);
        var chest = rig.Game.Add(LoopRig.Chest, 4, Inv);
        rig.Loop.HandLoot(rig.Player, twig.Id, lootAll: false);
        rig.Loop.ItemReceived(rig.Player, Twigs, chest.Id);   // Auto Loot's own move like a pickup, out of a chest
        Assert.Equal(0u, rig.Loop.Command(rig.Player, CommandKind.ToggleFocus).Focus);
        rig.Loop.ItemReceived(rig.Player, Twigs, twig.Id);    // the hand take itself
        Assert.Equal(Twigs, rig.Loop.Command(rig.Player, CommandKind.ToggleFocus).Focus);
    }

    [Fact]
    public void Two_hand_takes_of_the_same_item_each_wait_for_their_own_arrival()
    {
        var rig = Rig(false, _ => { });
        var a = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: Twigs);
        var b = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: Twigs);
        var chest = rig.Game.Add(LoopRig.Chest, 4, Inv);
        rig.Loop.HandLoot(rig.Player, a.Id, lootAll: false);
        rig.Loop.HandLoot(rig.Player, b.Id, lootAll: false);   // asked for before A's twigs arrived
        rig.Loop.ItemReceived(rig.Player, Twigs, chest.Id);     // a chest move of the same item is neither
        Assert.Equal(2, rig.Loop.Players[rig.Player].HandRequests.Count);
        rig.Loop.ItemReceived(rig.Player, Twigs, a.Id);         // A's arrival confirms A
        Assert.Equal([b.Id], rig.Loop.Players[rig.Player].HandRequests.Select(r => r.Host));
        Assert.Equal(Twigs, rig.Loop.Command(rig.Player, CommandKind.ToggleFocus).Focus);
        rig.Loop.ItemReceived(rig.Player, Twigs, b.Id);
        Assert.Empty(rig.Loop.Players[rig.Player].HandRequests);
    }

    [Fact]
    public void Pending_hand_takes_are_bounded_and_expire()
    {
        var rig = Rig(false, _ => { });
        var twigs = Enumerable.Range(1, LootLoop.MaxHandRequests + 3).Select(i => rig.Game.Add(LoopRig.Twig, i, [], pickupItem: Twigs)).ToList();
        foreach (var t in twigs) rig.Loop.HandLoot(rig.Player, t.Id, lootAll: false);
        rig.Loop.HandLoot(rig.Player, twigs[^1].Id, lootAll: false);   // the same host again: one request
        var requests = rig.Loop.Players[rig.Player].HandRequests;
        Assert.Equal(LootLoop.MaxHandRequests, requests.Count);
        Assert.Equal(twigs[^1].Id, requests[^1].Host);
        rig.Clock.NowMs += LootLoop.HandTakeWindowMs + 1;
        rig.Loop.ItemReceived(rig.Player, Twigs, twigs[^1].Id);   // too late
        Assert.Empty(requests);
        Assert.Equal(0u, rig.Loop.Command(rig.Player, CommandKind.ToggleFocus).Focus);
    }

    [Fact]
    public void An_arrival_that_names_no_source_still_confirms_a_hand_take()
    {
        var rig = Rig(false, _ => { });
        var twig = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: Twigs);
        rig.Loop.HandLoot(rig.Player, twig.Id, lootAll: false);
        rig.Loop.ItemReceived(rig.Player, Twigs, EntityId.None);
        Assert.Equal(Twigs, rig.Loop.Command(rig.Player, CommandKind.ToggleFocus).Focus);
    }
}
