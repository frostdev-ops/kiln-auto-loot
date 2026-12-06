// SPDX-License-Identifier: MIT
// 0.2.21 review: salvage destroys gear with Kiln 0.2.0-dev.32.11's checked take (Items.TakeChecked), which reads the gem
// slot inside the take itself, bound by reflection (written for the 0.2.0-dev.31.35 SDK, which has neither it nor
// Items.CheckedTakesAvailable). The binding is checked against a stand-in with 32.11's exact shape and, since 0.2.31,
// against this test host's Kiln 0.2.0-dev.32.24 (the minimum Kiln); on an older Kiln there is none: a rule's take is
// refused (Unavailable, the item stays marked) and kiln.log says so.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

/// <summary>Kiln 0.2.0-dev.32.11's Items.CheckedTakesAvailable and Items.TakeChecked (managed/services/Kiln.Items/
/// TakeChecked.cs at the 32.11 release): the same names, types and parameters.</summary>
public static class StandInCheckedItems
{
    public static bool Now = true;
    public static ItemsStatus Answer = ItemsStatus.Done;
    public static readonly List<(EntityId Target, InventorySlot Slot, bool DryRun)> Asked = [];
    public static bool CheckedTakesAvailable => Now;

    public static Task<ItemsResult> TakeChecked(EntityId target, InventorySlot slot, bool dryRun = false)
    {
        Asked.Add((target, slot, dryRun));
        return Task.FromResult(new ItemsResult(Answer, target, slot.Item, slot.Count, Answer == ItemsStatus.Done ? slot.Count : 0, [],
            "", 0, 1, dryRun));
    }
}

/// <summary>A take with another shape: not 32.11's.</summary>
public static class WrongShapeCheckedItems
{
    public static bool CheckedTakesAvailable => true;
    public static Task<bool> TakeChecked(EntityId target, InventorySlot slot, bool dryRun = false) => Task.FromResult(true);
}

/// <summary>The property without the take.</summary>
public static class NoTakeCheckedItems
{
    public static bool CheckedTakesAvailable => true;
}

public sealed class CheckedTakesTests
{
    private static readonly EntityId Player = new(1);

    private static InventorySlot Slot() =>
        new(new SlotId(0x3_0000_0500), new ItemId(9), 1, new EntityId(500), 25, ItemRarity.Rare, default, 0, false, false, false, 0);

    [Fact]
    public void The_binding_takes_through_a_take_of_32_11_s_exact_shape()
    {
        var b = CheckedTakes.Bind(typeof(StandInCheckedItems));
        Assert.NotNull(b);
        StandInCheckedItems.Asked.Clear();
        StandInCheckedItems.Answer = CheckedTakes.GemSocketed;
        try
        {
            var r = b.Take(Player, Slot(), false).Result;
            Assert.Equal(CheckedTakes.GemSocketed, r.Status);
            var asked = Assert.Single(StandInCheckedItems.Asked);
            Assert.Equal((Player, new EntityId(500), false), (asked.Target, asked.Slot.ItemEntity, asked.DryRun));
        }
        finally { StandInCheckedItems.Answer = ItemsStatus.Done; }
    }

    [Fact]
    public void The_binding_asks_Kiln_live_whether_checked_takes_run()
    {
        var b = CheckedTakes.Bind(typeof(StandInCheckedItems));
        try
        {
            StandInCheckedItems.Now = true;
            Assert.True(CheckedTakes.Ready(b));
            StandInCheckedItems.Now = false;
            Assert.False(CheckedTakes.Ready(b));
        }
        finally { StandInCheckedItems.Now = true; }
        Assert.False(CheckedTakes.Ready(null));
    }

    [Fact]
    public void A_different_shape_binds_nothing()
    {
        Assert.Null(CheckedTakes.Bind(typeof(WrongShapeCheckedItems)));
        Assert.Null(CheckedTakes.Bind(typeof(NoTakeCheckedItems)));
        Assert.Null(CheckedTakes.Bind(typeof(CheckedTakesTests)));
    }

    [Fact]
    public void Without_a_checked_take_a_rule_s_take_is_refused_and_kiln_log_says_so()
    {
        // 0.2.31: this test host runs Kiln 0.2.0-dev.32.24, the minimum Kiln: its checked take has 32.11's shape
        Assert.True(CheckedTakes.Installed);
        Assert.NotNull(CheckedTakes.Bind(typeof(Items)));
        // an older Kiln: no checked take bound, never ready
        Assert.False(CheckedTakes.Ready(null));
        Assert.Equal(TakeWay.None, KilnSalvageWorld.WayOf(rule: true, available: false, autoSalvage: true));     // a rule's: no take
        Assert.Equal(TakeWay.Plain, KilnSalvageWorld.WayOf(rule: false, available: false, autoSalvage: false));  // the player's: as in 0.2.20
        Assert.Equal(TakeWay.Checked, KilnSalvageWorld.WayOf(rule: true, available: true, autoSalvage: true));
        Assert.Equal(TakeWay.Checked, KilnSalvageWorld.WayOf(rule: false, available: true, autoSalvage: false));
        var none = KilnSalvageWorld.NoCheckedTake(Player, Slot());
        Assert.Equal(ItemsStatus.Unavailable, none.Status);
        Assert.Equal(0, none.Done);
        Assert.False(KilnSalvageWorld.Took(none));
        var off = CheckedTakes.Line(false, false);
        Assert.StartsWith("salvage takes: plain (Kiln 0.2.0-dev.32.11 or newer has them)", off);
        Assert.Contains("a salvage a player starts takes as in 0.2.20", off);
        Assert.Contains("Kiln says checked takes do not run here", CheckedTakes.Line(true, false));
        Assert.StartsWith("salvage takes: checked (Items.TakeChecked)", CheckedTakes.Line(true, true));
    }

    [Fact]
    public void A_take_s_status_has_its_name_in_kiln_log()
    {
        Assert.Equal("GemSocketed", CheckedTakes.Name(CheckedTakes.GemSocketed));
        Assert.Equal("Unavailable", CheckedTakes.Name(ItemsStatus.Unavailable));
        Assert.Equal(11, (int)CheckedTakes.GemSocketed);           // Kiln 0.2.0-dev.32.11's ItemsStatus.GemSocketed
        // 0.2.31: the minimum Kiln (0.2.0-dev.32.24, this test host's) names the value itself
        Assert.Equal(ItemsStatus.GemSocketed, CheckedTakes.GemSocketed);
        Assert.Equal("GemSocketed", CheckedTakes.Name(ItemsStatus.GemSocketed));
    }

    [Theory]
    [InlineData(ItemsStatus.Done, true)]
    [InlineData((ItemsStatus)11, false)]   // GemSocketed: a gem was in it
    [InlineData(ItemsStatus.SlotChanged, false)]
    [InlineData(ItemsStatus.Refused, false)]
    [InlineData(ItemsStatus.Unavailable, false)]
    [InlineData(ItemsStatus.Partial, false)]
    public void Only_Done_took_the_item(ItemsStatus status, bool took)
    {
        var slot = Slot();
        var r = new ItemsResult(status, Player, slot.Item, 1, took ? 1 : 0, [], "", 0, 1, false);
        Assert.Equal(took, KilnSalvageWorld.Took(r));
    }

    [Fact]
    public void A_rule_s_take_never_runs_while_automatic_salvage_is_off()
    {
        Assert.Equal(TakeWay.None, KilnSalvageWorld.WayOf(rule: true, available: true, autoSalvage: AutoSalvage.On));
        Assert.Equal(TakeWay.Checked, KilnSalvageWorld.WayOf(rule: false, available: true, autoSalvage: AutoSalvage.On));
    }
}
