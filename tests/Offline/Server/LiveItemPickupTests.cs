// SPDX-License-Identifier: MIT
// A pickup is judged by the item it carries, not by the item its template names (HadToRegister, 2026-11-30: in the
// Shroud the little Archaic Essence orbs were left while Wood Logs were on his skip list). The orbs a Shroud creature
// drops (LootPickup_Gravity_FogNestResource_T1..T7) name Wood Logs in their template, a placeholder: the game gives each
// its Archaic Essence when it spawns. The skip list judged them by the template's Wood Logs and left them all.
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class LiveItemPickupTests
{
    [Fact]
    public void A_pickup_whose_template_names_a_skipped_item_is_taken_when_it_carries_another()
    {
        // template yield: Twigs (1, on the skip list); the live pickup carries an apple (6)
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        rig.Game.Add(LoopRig.Twig, 3, [], pickupItem: 6);
        rig.ScanFor(3000);
        Assert.Single(rig.Game.Loots.Select(l => l.Host).Distinct());
        Assert.Equal(0, rig.Loop.Counters.YieldSkipped);
    }

    [Fact]
    public void A_pickup_carrying_a_skipped_item_stays_whatever_its_template_names()
    {
        // template yield: an apple (6); the live pickup carries Twigs (1, on the skip list)
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        rig.Game.Add(LoopRig.Mushroom, 3, [], pickupItem: 1);
        rig.ScanFor(3000);
        Assert.Empty(rig.Game.Loots);
        Assert.True(rig.Loop.Counters.YieldSkipped > 0);
        // the note names the item it carries
        Assert.Contains(rig.Notices, n => n.Msg.ItemId == 1);
    }

    [Fact]
    public void A_pickup_with_an_inventory_of_its_own_keeps_its_template_yield()
    {
        // its pickup names Twigs (1), its stock holds an apple (6, on the skip list): the take hands the stock over, so
        // the item the pickup carries is not all it gives (review of 0.2.15: the event flowers' stock fell out of the
        // skip check)
        var rig = new LoopRig(s => s.SkipList = "=Apple");
        rig.Game.Add(LoopRig.Flower, 3, LoopRig.OfferInv, pickupItem: 1).Offer = new Offer(true, false, 77);
        rig.ScanFor(3000);
        Assert.Empty(rig.Game.Loots);
        Assert.Empty(rig.Game.Interacts);
        Assert.True(rig.Loop.Counters.YieldSkipped > 0);
    }

    [Fact]
    public void A_static_pickup_carrying_another_item_than_its_template_names_is_still_judged_by_its_template()
    {
        // template yield: an apple (6, on the skip list); the live pickup carries flint (7), its inventory the apple
        var rig = new LoopRig(s => s.SkipList = "=Apple");
        rig.Game.Add(LoopRig.Mushroom, 3, LoopRig.OfferInv, pickupItem: 7).Offer = new Offer(true, false, 77);
        rig.ScanFor(3000);
        Assert.Empty(rig.Game.Loots);
    }

    [Fact]
    public void A_pickup_carrying_a_quest_item_stays_whatever_its_template_names()
    {
        // template yield: Twigs (1); the live pickup carries the Old Key (4), a quest item
        var rig = new LoopRig(quest: [4]);
        rig.Game.Add(LoopRig.Twig, 3, [], pickupItem: 4);
        rig.ScanFor(3000);
        Assert.Empty(rig.Game.Loots);
        // the same pickup carrying its own item is taken
        rig.Game.Add(LoopRig.Twig, 4, [], pickupItem: 1);
        rig.ScanFor(3000);
        Assert.Single(rig.Game.Loots.Select(l => l.Host).Distinct());
    }

    [Fact]
    public void A_pickup_without_a_live_item_is_still_judged_by_its_template()
    {
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        rig.Game.Add(LoopRig.Twig, 3, [], pickupItem: 0);
        rig.ScanFor(3000);
        Assert.Empty(rig.Game.Loots);
        Assert.True(rig.Loop.Counters.YieldSkipped > 0);
    }

    // ---------------------------------------------------------------- Enshrouded's update of 2026-12-01 (0.2.18)

    [Fact]
    public void On_the_updated_game_the_pickups_come_from_DynamicRuntimePickupItem()
    {
        // no entity has PickupItem there; a walk-over drop has no offer either, so only the new list names it
        var rig = new LoopRig();
        rig.Game.UpdatedBuild();
        var twig = rig.Game.Add(LoopRig.Twig, 3, [], pickupItem: 1);
        Assert.DoesNotContain(LootLoop.PickupComponent, twig.Components);
        rig.ScanFor(3000);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
        Assert.True(rig.Game.FindCalls.GetValueOrDefault("DynamicRuntimePickupItem") > 0);
        Assert.False(rig.Game.FindCalls.ContainsKey(LootLoop.PickupComponent));
    }

    [Fact]
    public void A_placed_pickup_without_its_own_item_counts_as_its_template_s_item_for_the_only_list()
    {
        // item id 0 (every pickup the world placed, since the update): the game gives the template's Twigs (1)
        var rig = new LoopRig(s => { s.ItemFilter = KilnAutoLoot.Core.FilterMode.Only; s.OnlyList = "=Twigs"; });
        rig.Game.UpdatedBuild();
        var twig = rig.Game.Add(LoopRig.Twig, 3, [], pickupItem: 0);
        rig.ScanFor(3000);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
        Assert.Equal(0, rig.Loop.Counters.NotListed);
    }

    [Fact]
    public void A_hand_take_of_a_placed_pickup_names_its_template_s_item()
    {
        var rig = new LoopRig();
        rig.Game.UpdatedBuild();
        var twig = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 0);
        Assert.Equal(1u, rig.Loop.HandPickupItem(twig.Id));
        // a generic drop without an item names none (the game sets its item at the spawn)
        var generic = rig.Game.Add(LoopRig.Generic, 2, [], pickupItem: 0);
        Assert.Null(rig.Loop.HandPickupItem(generic.Id));
    }

    // ---------------------------------------------------------------- the updated game's templates (0.2.19)

    /// <summary>A loop on the template table the rules make of the updated game's own templates (RuntimePickupItem in
    /// PickupItem's place: UpdatedGamePickupTests.World).</summary>
    private static (LoopRig Rig, KilnAutoLoot.Core.TemplateFacts Logs, KilnAutoLoot.Core.TemplateFacts Stones,
        KilnAutoLoot.Core.TemplateFacts Generic) UpdatedWorld(Action<KilnAutoLoot.Core.PersonalSettings>? settings = null)
    {
        var (logs, stones, generic, all) = UpdatedGamePickupTests.World();
        var rules = KilnAutoLoot.Core.GameRules.Classify(new KilnAutoLoot.Core.GameFacts(all, UpdatedGamePickupTests.Items));
        var rig = new LoopRig(settings, templates: KilnAutoLoot.Core.TemplateTable.FromRules(rules.Templates));
        rig.Game.UpdatedBuild();
        return (rig, logs, stones, generic);
    }

    [Fact]
    public void On_the_updated_game_the_logs_a_tree_drops_are_taken()
    {
        // Nyssara (0.2.18): chopped wood sometimes stayed until she walked over it. A tree drops loose logs as their own
        // template (item id 0: the game gives the template's Wood Logs) and as the generic drop carrying Wood Logs; 0.2.18
        // took only the second kind. A walk-over drop is found by its pickup alone.
        var (rig, logs, _, generic) = UpdatedWorld();
        var own = rig.Game.Add(logs.Guid, 3, [], pickupItem: 0);
        var carried = rig.Game.Add(generic.Guid, 4, [], pickupItem: UpdatedGamePickupTests.Logs);
        rig.ScanFor(3000);
        Assert.Contains(rig.Game.Loots, l => l.Host == own.Id);
        Assert.Contains(rig.Game.Loots, l => l.Host == carried.Id);
        Assert.Equal(0, rig.Loop.Counters.UnknownTemplates);
    }

    [Fact]
    public void On_the_updated_game_a_boulder_s_stones_are_taken_and_follow_the_stones_switch()
    {
        // the loose stones a stone node drops by reference: 0.2.18 judged them a generic drop with no item and left them
        var (rig, _, stones, _) = UpdatedWorld();
        var stone = rig.Game.Add(stones.Guid, 3, [LootLoop.OfferComponent], pickupItem: 0);
        rig.ScanFor(3000);
        Assert.Contains(rig.Game.Loots, l => l.Host == stone.Id);
        Assert.Equal(0, rig.Loop.Counters.GenericLeft);
        // Stones off: they stay
        var (off, _, offStones, _) = UpdatedWorld(s => s.Stones = false);
        var left = off.Game.Add(offStones.Guid, 3, [LootLoop.OfferComponent], pickupItem: 0);
        off.ScanFor(3000);
        Assert.DoesNotContain(off.Game.Loots, l => l.Host == left.Id);
    }

    [Fact]
    public void On_the_updated_game_a_generic_drop_without_an_item_still_stays()
    {
        // the generic drop's template names no item (RuntimePickupItem id 0): one that carries none stays, as before
        var (rig, _, _, generic) = UpdatedWorld();
        var empty = rig.Game.Add(generic.Guid, 3, [], pickupItem: 0);
        rig.ScanFor(3000);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == empty.Id);
        Assert.True(rig.Loop.Counters.GenericLeft > 0);
    }

    [Fact]
    public void Before_the_update_a_pickup_without_an_item_yet_is_never_taken_as_its_template_s_item()
    {
        // item id 0 on the older builds is a drop the game has not given its item yet (its template may name a stand-in,
        // as the Shroud's orbs name Wood Logs): the only list, the focus and a hand take judge it as 0.2.17 did
        var rig = new LoopRig(s => { s.ItemFilter = KilnAutoLoot.Core.FilterMode.Only; s.OnlyList = "=Twigs"; });
        var twig = rig.Game.Add(LoopRig.Twig, 3, [], pickupItem: 0);
        rig.ScanFor(3000);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == twig.Id);
        Assert.True(rig.Loop.Counters.NotListed > 0);
        Assert.Null(rig.Loop.HandPickupItem(twig.Id));
        // once the game gives it its item, it is taken
        rig.Game.Entities[twig.Id].PickupItem = 1;
        rig.ScanFor(3000);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
    }
}
