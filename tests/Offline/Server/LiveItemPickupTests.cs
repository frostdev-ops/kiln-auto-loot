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
    public void A_pickup_without_a_live_item_is_still_judged_by_its_template()
    {
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        rig.Game.Add(LoopRig.Twig, 3, [], pickupItem: 0);
        rig.ScanFor(3000);
        Assert.Empty(rig.Game.Loots);
        Assert.True(rig.Loop.Counters.YieldSkipped > 0);
    }
}
