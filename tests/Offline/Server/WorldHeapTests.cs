// SPDX-License-Identifier: MIT
// 0.2.28: run a heap through the real classification and container loop, not just the template predicate.
// The fake records sends; it does not roll loot or simulate the game's DestroyOnLoot system.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class WorldHeapTests
{
    private static readonly string[] Components =
        ["DefaultInventory", "InventorySetup", "InteractionOfferRuntime", "Destructible", "DestroyOnLoot", "RandomLootSlotCount"];

    private static readonly TemplateFacts Heap = Facts.T("Prop_Mines_oldTools_free_4m_02_earlyGame_DONOTPLACE", Components);

    private static TemplateTable Table(params TemplateFacts[] templates)
    {
        var c = Facts.Run(templates);
        var table = TemplateTable.Empty();
        table.Fill(c.Templates, c.WorldLootOnly);
        return table;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Search_waits_then_reads_slots_and_never_loots_all_when_an_item_is_skipped(bool pickupMoves)
    {
        var rig = new LoopRig(s => s.SkipList = "=Flint", templates: Table(Heap));
        rig.Game.PickupMoves = pickupMoves;
        var heap = rig.Game.Add(Heap.Guid, 3, [LootLoop.OfferComponent]);
        heap.Offer = new Offer(true, false, 1);
        rig.ScanAfter(100);
        rig.ScanFor(800);
        Assert.Empty(rig.Game.Interacts);
        rig.ScanFor(200);
        Assert.Single(rig.Game.Interacts);
        Assert.Empty(rig.Game.Loots);
        Assert.Empty(rig.Game.Moves);

        // Search made an inventory available and changed the offer. The roll itself belongs to the game.
        heap.Components.Add(LootLoop.InventoryComponent);
        heap.Slots = [new ContainerSlot(11, 2, 3), new ContainerSlot(12, 7, 1)];
        heap.Offer = new Offer(true, false, 2);
        rig.ScanAfter(100);
        var move = Assert.Single(rig.Game.Moves);
        Assert.Equal((heap.Id, 11ul, rig.Player), (move.From, move.Slot, move.To));
        Assert.Equal(pickupMoves, Assert.Single(rig.Game.MovePickups));
        Assert.Empty(rig.Game.Loots);

        move.Done(new MoveAnswer(MoveOutcome.Done, 3, "Done", "", 3));
        heap.Slots = [new ContainerSlot(12, 7, 1)];
        rig.Game.Clear();
        rig.ScanFor(1000);
        Assert.Empty(rig.Game.Loots);
        Assert.Empty(rig.Game.Moves);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Quest_items_in_a_heap_follow_leaveQuestItems(bool leave)
    {
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.LeaveQuestItems = leave; }, quest: [4], templates: Table(Heap));
        var heap = rig.Game.Add(Heap.Guid, 3, [LootLoop.InventoryComponent]);
        heap.Slots = [new ContainerSlot(11, 2, 3), new ContainerSlot(12, 4, 1)];
        rig.ScanAfter(100);
        if (leave)
        {
            Assert.Empty(rig.Game.Loots);
            Assert.Equal(11ul, Assert.Single(rig.Game.Moves).Slot);
        }
        else
        {
            Assert.Single(rig.Game.Loots);
            Assert.Empty(rig.Game.Moves);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_unreadable_or_empty_heap_never_gets_an_unfiltered_loot_all(bool readable)
    {
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.SkipList = "=Flint"; }, templates: Table(Heap));
        var heap = rig.Game.Add(Heap.Guid, 3, [LootLoop.InventoryComponent]);
        heap.Slots = readable ? [] : null;
        rig.ScanFor(1000);
        Assert.Empty(rig.Game.Loots);
        Assert.Empty(rig.Game.Moves);
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("radius")]
    [InlineData("sight")]
    public void Heaps_keep_the_chest_switch_radius_and_sight_gates(string gate)
    {
        var rig = new LoopRig(s =>
        {
            s.OpenDelay = 0;
            s.Radius = 10;
            s.Chests = gate != "switch";
            s.ChestsRadius = gate == "radius" ? 2 : 10;
            s.VisibleOnly = true;
        }, templates: Table(Heap));
        var heap = rig.Game.Add(Heap.Guid, 3, LoopRig.OfferInv);
        heap.Offer = new Offer(true, false, 1);
        heap.Slots = [new ContainerSlot(11, 2, 3)];
        if (gate == "sight") heap.Sight = Sight.Hidden;
        rig.ScanFor(1000);
        Assert.Empty(rig.Game.Interacts);
        Assert.Empty(rig.Game.Loots);
        Assert.Empty(rig.Game.Moves);
    }

    [Fact]
    public void World_heaps_follow_world_chests_in_a_base_but_built_and_story_containers_stay()
    {
        var built = Facts.T("_DONOTPLACE_Prop_Furniture_Crate_01_crafted", Components);
        var story = Facts.T("Prop_Vukah_Camp_Quest_TrashHeap_DONOTPLACE", Components);
        var storage = Facts.T("Prop_Storage_DONOTPLACE", Components);
        var item = Facts.I(20, "Storage", "Furniture", templates: [storage.Guid]);
        var c = Facts.Run([Heap, built, story, storage], [item]);
        Assert.Null(Facts.Rule(c, built));
        Assert.Null(Facts.Rule(c, story));
        Assert.Null(Facts.Rule(c, storage));
        Assert.DoesNotContain(built.Guid, c.WorldLootOnly);
        Assert.DoesNotContain(story.Guid, c.WorldLootOnly);
        Assert.DoesNotContain(storage.Guid, c.WorldLootOnly);

        var rig = new LoopRig(s => s.OpenDelay = 0, templates: Table(Heap));
        rig.Game.PlayerList[0] = rig.Game.PlayerList[0] with { NearBase = true };
        var heap = rig.Game.Add(Heap.Guid, 3, [LootLoop.InventoryComponent]);
        heap.Slots = [new ContainerSlot(11, 2, 3)];
        rig.ScanAfter(100);
        Assert.Single(rig.Game.Loots); // searching world containers is not smashing; no blanket base exclusion
    }
}
