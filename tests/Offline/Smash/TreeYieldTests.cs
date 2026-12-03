// SPDX-License-Identifier: MIT
// 0.2.24 (IamSky009): what a tree gives, read from the game data (SmashTargets.TreeYield, GameRules), and whether the
// player's item filter leaves it standing (SmashRules.TreeLeft), judged as a bush or crop is.
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.Smash;

public sealed class TreeYieldTests
{
    private const uint Logs = 722268629, Twigs = 1798662696, Resin = 4109728689;

    private static readonly Dictionary<string, string> Wood = new() { ["MiningNode.resourceType"] = "Wood" };

    private static ItemFilter Filter(FilterMode mode = FilterMode.Skip, uint[]? skip = null, uint[]? only = null, uint focus = 0) =>
        new(mode, new IgnoreList("", ItemTable.Empty()).WithIds(skip ?? []),
            new IgnoreList("", ItemTable.Empty()).WithIds(only ?? []), focus);

    // ---- the rule

    [Fact]
    public void Skip_mode_leaves_a_tree_for_any_one_skipped_item()
    {
        Assert.Equal(ItemRefusal.Skipped, SmashRules.TreeLeft([Logs, Twigs, Resin], Filter(skip: [Twigs]), out var item));
        Assert.Equal(Twigs, item);
        Assert.Equal(ItemRefusal.None, SmashRules.TreeLeft([Logs, Twigs, Resin], Filter(skip: [12345]), out item));
        Assert.Equal(0u, item);
        Assert.Equal(ItemRefusal.None, SmashRules.TreeLeft([], Filter(skip: [Logs]), out _));   // not known: brought down
    }

    [Fact]
    public void Only_mode_needs_one_item_on_the_only_list_and_a_known_yield()
    {
        Assert.Equal(ItemRefusal.None, SmashRules.TreeLeft([Logs, Resin], Filter(FilterMode.Only, skip: [Logs], only: [Logs]), out _));
        Assert.Equal(ItemRefusal.NotListed, SmashRules.TreeLeft([Logs, Resin], Filter(FilterMode.Only, only: [Twigs]), out _));
        Assert.Equal(ItemRefusal.NotListed, SmashRules.TreeLeft([], Filter(FilterMode.Only, only: [Logs]), out _));
    }

    [Fact]
    public void Gather_focus_passes_over_the_skip_list()
    {
        Assert.Equal(ItemRefusal.None, SmashRules.TreeLeft([Logs, Resin], Filter(skip: [Logs, Resin], focus: Logs), out _));
        Assert.Equal(ItemRefusal.NotFocus, SmashRules.TreeLeft([Twigs], Filter(focus: Logs), out _));
        Assert.Equal(ItemRefusal.NotFocus, SmashRules.TreeLeft([], Filter(focus: Logs), out _));
    }

    [Fact]
    public void No_filter_leaves_nothing()
    {
        Assert.Equal(ItemRefusal.None, SmashRules.TreeLeft([Logs], null, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Judging_tree_yields_does_not_allocate_per_tree(bool useList)
    {
        IReadOnlyList<uint> yield = useList ? new List<uint> { Logs, Twigs, Resin } : new uint[] { Logs, Twigs, Resin };
        ItemFilter[] filters = [Filter(), Filter(skip: [Logs]), Filter(FilterMode.Only, only: [Resin]), Filter(focus: Twigs)];
        for (var i = 0; i < 200; i++)
            foreach (var filter in filters) SmashRules.TreeLeft(yield, filter, out _);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            foreach (var filter in filters) SmashRules.TreeLeft(yield, filter, out _);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, bytes);
    }

    // ---- 0.2.25 (IamSky009's idea): "Trees with skipped items: Cut down". What the filter leaves stays on the ground
    // (PickupHold), so a tree comes down for anything it gives that the filter takes.

    [Fact]
    public void Cut_down_brings_a_tree_down_for_any_item_it_gives_that_is_not_skipped()
    {
        Assert.Equal(ItemRefusal.None, SmashRules.TreeLeft([Logs, Twigs, Resin], Filter(skip: [Twigs, Resin]), out var item, cutDown: true));
        Assert.Equal(0u, item);
        Assert.Equal(ItemRefusal.None, SmashRules.TreeLeft([], Filter(skip: [Logs]), out _, cutDown: true));   // not known: down, as before
        // everything it gives is skipped: felling it would give nothing, so it stays (the first item names it)
        Assert.Equal(ItemRefusal.Skipped, SmashRules.TreeLeft([Logs, Twigs, Resin], Filter(skip: [Logs, Twigs, Resin]), out item, cutDown: true));
        Assert.Equal(Logs, item);
        Assert.Equal(ItemRefusal.None, SmashRules.TreeLeft([Logs], null, out _, cutDown: true));
    }

    [Fact]
    public void Leave_standing_is_the_0_2_24_rule_unchanged()
    {
        foreach (var filter in new[] { Filter(), Filter(skip: [Twigs]), Filter(skip: [Logs, Twigs, Resin]), Filter(FilterMode.Only, only: [Resin]),
                     Filter(FilterMode.Only, only: [12345]), Filter(focus: Twigs), Filter(skip: [Twigs], focus: 12345) })
            foreach (var yield in new IReadOnlyList<uint>[] { [Logs, Twigs, Resin], [Resin], [] })
            {
                var byDefault = SmashRules.TreeLeft(yield, filter, out var a);
                var leave = SmashRules.TreeLeft(yield, filter, out var b, cutDown: false);
                Assert.Equal(byDefault, leave);
                Assert.Equal(a, b);
            }
        Assert.Equal(ItemRefusal.Skipped, SmashRules.TreeLeft([Logs, Twigs, Resin], Filter(skip: [Twigs]), out var item));
        Assert.Equal(Twigs, item);
    }

    [Fact]
    public void Cut_down_leaves_the_only_list_and_the_gather_focus_as_they_were()
    {
        foreach (var cut in new[] { false, true })
        {
            Assert.Equal(ItemRefusal.None, SmashRules.TreeLeft([Logs, Resin], Filter(FilterMode.Only, only: [Resin]), out _, cut));
            Assert.Equal(ItemRefusal.NotListed, SmashRules.TreeLeft([Logs, Resin], Filter(FilterMode.Only, only: [Twigs]), out _, cut));
            Assert.Equal(ItemRefusal.NotListed, SmashRules.TreeLeft([], Filter(FilterMode.Only, only: [Logs]), out _, cut));
            Assert.Equal(ItemRefusal.None, SmashRules.TreeLeft([Logs, Resin], Filter(skip: [Logs], focus: Logs), out _, cut));
            Assert.Equal(ItemRefusal.NotFocus, SmashRules.TreeLeft([Twigs], Filter(focus: Logs), out _, cut));
        }
    }

    [Fact]
    public void Cut_down_judges_trees_without_allocating()
    {
        IReadOnlyList<uint> yield = new List<uint> { Logs, Twigs, Resin };
        ItemFilter[] filters = [Filter(), Filter(skip: [Logs]), Filter(skip: [Logs, Twigs, Resin]), Filter(FilterMode.Only, only: [Resin])];
        for (var i = 0; i < 200; i++)
            foreach (var filter in filters) SmashRules.TreeLeft(yield, filter, out _, cutDown: true);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            foreach (var filter in filters) SmashRules.TreeLeft(yield, filter, out _, cutDown: true);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Cut_down_is_in_effect_only_with_the_choice_tree_cutting_on_and_a_server_that_can_hold_pickups()
    {
        static PersonalSettings On() => new() { FellTrees = true, TreesWithSkipped = SkippedTrees.CutDown };
        var limits = new ServerLimits();
        Assert.True(SmashRules.CutsSkippedTrees(On(), limits, holdWorks: true));
        Assert.False(SmashRules.CutsSkippedTrees(On(), limits, holdWorks: false));   // then 0.2.24's rule: the tree stays
        Assert.False(SmashRules.CutsSkippedTrees(new PersonalSettings { FellTrees = true }, limits, true));   // the default
        Assert.False(SmashRules.CutsSkippedTrees(new PersonalSettings { TreesWithSkipped = SkippedTrees.CutDown }, limits, true));   // no felling
        var noLoot = On(); noLoot.Looting = false;                // F9
        var noSmash = On(); noSmash.Smash = false;
        var corpses = On(); corpses.CorpsesOnly = true;
        foreach (var s in new[] { noLoot, noSmash, corpses })
            Assert.False(SmashRules.CutsSkippedTrees(s, limits, true));
        Assert.False(SmashRules.CutsSkippedTrees(On(), new ServerLimits { AllowFelling = false }, true));
        Assert.False(SmashRules.CutsSkippedTrees(On(), new ServerLimits { AllowSmash = false }, true));
        var on = On();
        for (var i = 0; i < 200; i++) SmashRules.CutsSkippedTrees(on, limits, true);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) SmashRules.CutsSkippedTrees(on, limits, true);   // every step, every player
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    // ---- the yield from the game data: ResourceNodePickupDrops.drops[i].entity (a loose pickup) and .item (an item)

    [Fact]
    public void A_tree_gives_the_items_of_the_pickups_and_items_its_drop_list_names()
    {
        var logs = Facts.T("LootPickup_Gravity_Wood_Loose", ["RuntimePickupItem"], yield: [Logs]);
        var resin = Facts.T("LootPickup_Gravity_Resin", ["RuntimePickupItem"], yield: [Resin]);
        var generic = Facts.T("Base_LootPickup_Generic_Gravity", ["RuntimePickupItem"]);
        var twigItem = Facts.I(Twigs, "Material_T1_Twigs", "Materials");
        var tree = Facts.T("Scatter_Loot_DeepForest_Above_Tree_01_a", ["Destructible", "MiningNode", "ResourceNodePickupDrops"],
            new(Wood)
            {
                ["ResourceNodePickupDrops.pickupItemReference"] = generic.Guid.ToString(),
                ["ResourceNodePickupDrops.drops"] = "[3]",
                ["ResourceNodePickupDrops.drops[0].entity"] = logs.Guid.ToString(),
                ["ResourceNodePickupDrops.drops[0].item"] = Guid.Empty.ToString(),
                ["ResourceNodePickupDrops.drops[1].entity"] = resin.Guid.ToString(),
                ["ResourceNodePickupDrops.drops[1].item"] = Guid.Empty.ToString(),
                ["ResourceNodePickupDrops.drops[2].entity"] = Guid.Empty.ToString(),
                ["ResourceNodePickupDrops.drops[2].item"] = twigItem.Guid.ToString(),
            }, drops: [generic.Guid]);
        var bare = Facts.T("Scatter_Loot_Tree_Stump_01", ["Destructible", "MiningNode"], new(Wood));
        var c = Facts.Run([logs, resin, generic, tree, bare], [twigItem]);
        Assert.Equal(SmashKind.Tree, c.Smash[tree.Guid]);
        Assert.Equal(new[] { Logs, Resin, Twigs }.Order(), c.TreeYields[tree.Guid].Order());
        Assert.False(c.TreeYields.ContainsKey(bare.Guid));   // nothing known: not in the list

        var table = SmashTable.FromKinds(c.Smash, c.TreeYields);
        Assert.Equal(3, table.TreeYield(tree.Guid).Count);
        Assert.Empty(table.TreeYield(bare.Guid));
    }
}
