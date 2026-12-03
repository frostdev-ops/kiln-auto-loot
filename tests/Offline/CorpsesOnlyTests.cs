// SPDX-License-Identifier: MIT
// "Loot corpses only" (0.2.20, asked by p0nx77): one switch for corpses and what defeated enemies drop, nothing else,
// with every other switch kept as it is. The rules (LootRules), where an enemy's drop comes from (TemplateRules,
// GameRules, GenericDrops) and the window's greyed entries (SettingCatalog).
using System.Reflection;
using KilnAutoLoot.Client;
using KilnAutoLoot.Core;
using static KilnAutoLoot.Offline.Fixtures;

namespace KilnAutoLoot.Offline;

public class CorpsesOnlyTests
{
    private static readonly IgnoreList NoIgnore = Ignore("");

    private static Verdict D(TemplateRule r, PersonalSettings s, bool released = false, float d2 = 1f,
        DropSource drop = DropSource.None, bool inBase = false) =>
        LootRules.Decide(r, released, d2, s, ItemFilter.SkipOnly(NoIgnore), out _, inBase, drop);

    /// <summary>Every switch on (fish and farm animal produce too, which are off by default), and corpses only.</summary>
    private static PersonalSettings AllOn(bool corpsesOnly = true) => new()
    {
        CorpsesOnly = corpsesOnly, GroundLoot = true, Stones = true, OldBooks = true, Collectibles = true, Plants = true,
        Critters = true, Crops = true, CropsInBase = true, Fish = true, AnimalProduce = true, Corpses = true, Bosses = true,
        Elites = true, Chests = true, Smash = true, SmashBuildables = true, FellTrees = true, SmashHives = true,
    };

    public static TheoryData<Group> OtherGroups => new()
    {
        Group.Ground, Group.Collectible, Group.Plant, Group.Farm, Group.Critter, Group.Chest, Group.Fish, Group.Livestock,
    };

    [Theory]
    [MemberData(nameof(OtherGroups))]
    public void Every_other_group_is_left_whatever_its_switch_says(Group g)
    {
        Assert.Equal(Verdict.Allowed, D(Rule(g), AllOn(corpsesOnly: false), released: g is not (Group.Ground or Group.Collectible or Group.Critter or Group.Fish)));
        foreach (var released in new[] { false, true })
        foreach (var inBase in new[] { false, true })
            Assert.Equal(Verdict.GroupOff, D(Rule(g), AllOn(), released, inBase: inBase));
        // a world plant a planted crop grows into, and stones and old books on the ground: nothing of it either
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Plant, TemplateFlags.Grown), AllOn(), released: true, inBase: true));
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Ground, TemplateFlags.Stone), AllOn()));
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Ground, TemplateFlags.Decor), AllOn()));
    }

    [Fact]
    public void Corpses_are_emptied_also_with_the_corpse_switch_off()
    {
        foreach (var corpses in new[] { true, false })
        {
            var s = AllOn();
            s.Corpses = corpses;
            Assert.Equal(Verdict.Allowed, D(Rule(Group.Corpse), s, released: true));                     // an enemy's corpse
            Assert.Equal(Verdict.Allowed, D(Rule(Group.Corpse, TemplateFlags.Drop, 6), s, released: true)); // parts and bones
            Assert.Equal(Verdict.Allowed, D(Rule(Group.Enemy), s, released: true));                      // a dead enemy
        }
        // never a living enemy, never boss loot
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Enemy), AllOn(), released: false));
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Boss), AllOn(), released: true));
        // and without it the corpse switch decides as before
        var off = AllOn(corpsesOnly: false);
        off.Corpses = false;
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Corpse), off, released: true));
    }

    [Theory]
    [InlineData(TemplateFlags.Boss, true)]
    [InlineData(TemplateFlags.Boss | TemplateFlags.Elite, true)]   // a boss that is also an elite is a boss
    [InlineData(TemplateFlags.Elite, false)]
    public void Bosses_follow_the_bosses_switch_and_elites_the_elites_switch(TemplateFlags flag, bool boss)
    {
        var s = AllOn();
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Corpse, flag), s, released: true));
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Enemy, flag), s, released: true));
        if (boss) s.Bosses = false;
        else s.Elites = false;
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Corpse, flag), s, released: true));
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Enemy, flag), s, released: true));
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Corpse), s, released: true));   // a plain enemy's corpse still goes
        // the other switch off instead: taken (0.2.26)
        var other = AllOn();
        if (boss) other.Elites = false;
        else other.Bosses = false;
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Corpse, flag), other, released: true));
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Enemy, flag), other, released: true));
    }

    [Fact]
    public void What_a_defeated_enemy_dropped_goes_with_its_corpse()
    {
        var s = AllOn();
        s.GroundLoot = s.Collectibles = false;   // the ground switches do not matter
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, drop: DropSource.Enemy));
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Collectible, TemplateFlags.Generic, 7), s, drop: DropSource.Enemy));
        // not an enemy's: left
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, drop: DropSource.None));
        // only what lies on the ground as a pickup; a plant, chest or container-path heap is never an enemy's drop
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Plant), s, released: true, drop: DropSource.Enemy));
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Chest), s, released: true, drop: DropSource.Enemy));
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Ground), s, released: true, drop: DropSource.Enemy));
        // a boss's drop follows the bosses switch, an elite's the elites switch, as their corpses (0.2.26)
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, drop: DropSource.Boss));
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, drop: DropSource.Elite));
        s.Bosses = false;
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, drop: DropSource.Boss));
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, drop: DropSource.Elite));
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, drop: DropSource.Enemy));
        s.Bosses = true;
        s.Elites = false;
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, drop: DropSource.Boss));
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, drop: DropSource.Elite));
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, drop: DropSource.Enemy));
    }

    [Fact]
    public void An_enemy_drop_reaches_as_far_as_the_corpse_radius_and_keeps_the_skip_list()
    {
        var s = AllOn();
        s.Radius = 15;
        s.GroundRadius = 30;
        s.CorpsesRadius = 5;
        var drop = Rule(Group.Ground, TemplateFlags.Generic, 7);
        Assert.Equal(Verdict.Allowed, D(drop, s, d2: 4 * 4, drop: DropSource.Enemy));
        Assert.Equal(Verdict.RadiusOut, D(drop, s, d2: 6 * 6, drop: DropSource.Enemy));
        var skip = LootRules.Decide(drop, false, 1f, s, ItemFilter.SkipOnly(Ignore("=Flint")), out var notice, drop: DropSource.Enemy);
        Assert.Equal(Verdict.YieldIgnored, skip);
        Assert.Equal(7u, notice);
    }

    [Fact]
    public void Without_corpses_only_an_enemy_drop_is_ground_loot_as_before()
    {
        var s = AllOn(corpsesOnly: false);
        s.GroundLoot = false;
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, drop: DropSource.Enemy));
        s.GroundLoot = true;
        s.CorpsesRadius = 2;
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Ground, TemplateFlags.Generic, 7), s, d2: 10 * 10, drop: DropSource.Enemy));
    }

    [Fact]
    public void Whose_drop_a_pickup_is_comes_from_its_flags_and_where_enemies_fell()
    {
        var asked = 0;
        DropSource Fell(DropSource d) { asked++; return d; }
        Assert.Equal(DropSource.Enemy, LootRules.DropSourceOf(TemplateFlags.FromEnemy, () => Fell(DropSource.None)));
        Assert.Equal(DropSource.None, LootRules.DropSourceOf(TemplateFlags.Generic, () => Fell(DropSource.Enemy)));
        Assert.Equal(0, asked);   // where enemies fell is asked only for a drop other things drop too
        Assert.Equal(DropSource.Boss, LootRules.DropSourceOf(TemplateFlags.Generic | TemplateFlags.MaybeFromEnemy, () => Fell(DropSource.Boss)));
        Assert.Equal(DropSource.None, LootRules.DropSourceOf(TemplateFlags.MaybeFromEnemy, () => Fell(DropSource.None)));
        Assert.Equal(2, asked);
    }

    [Fact]
    public void The_search_reaches_as_far_as_corpses_do()
    {
        var s = new PersonalSettings { CorpsesOnly = true, Radius = 15, GroundRadius = 40, ChestsRadius = 30 };
        Assert.Equal(15f, LootRules.SearchRadius(s));
        s.CorpsesRadius = 25;
        Assert.Equal(25f, LootRules.SearchRadius(s));
        s.CorpsesOnly = false;
        Assert.Equal(40f, LootRules.SearchRadius(s));
    }

    [Fact]
    public void Turning_it_on_and_off_never_changes_the_other_switches()
    {
        // a player's own setup: some groups off, smashing on, own radii
        var mine = new PersonalSettings
        {
            GroundLoot = true, Stones = false, Collectibles = true, Plants = false, Critters = true, Crops = false,
            CropsInBase = true, Fish = true, AnimalProduce = false, Corpses = false, Bosses = false, Chests = true,
            Smash = true, FellTrees = true, SmashHives = false, GroundRadius = 22, CorpsesRadius = 9, SkipList = "=Flint",
        };
        var before = Scalars(mine);
        var on = mine.Clone();
        on.CorpsesOnly = true;
        // the rules, the server's clamp and the JSON the settings travel as leave every other value as it was
        foreach (var g in Enum.GetValues<Group>())
            D(Rule(g), on, released: true, drop: DropSource.Enemy);
        var clamped = SettingsRules.Clamp(on, new ServerLimits());
        var sent = KilnAutoLoot.Net.SettingsJson.Read(KilnAutoLoot.Net.SettingsJson.Write(on))!;
        foreach (var copy in new[] { on, clamped, sent })
        {
            Assert.True(copy.CorpsesOnly);
            var after = Scalars(copy);
            after.Remove(nameof(PersonalSettings.CorpsesOnly));
            var expected = new Dictionary<string, object?>(before);
            expected.Remove(nameof(PersonalSettings.CorpsesOnly));
            Assert.Equal(expected, after);
        }
        // off again: the player's own switches decide exactly as before
        var off = clamped.Clone();
        off.CorpsesOnly = false;
        foreach (var g in Enum.GetValues<Group>())
        foreach (var released in new[] { false, true })
            Assert.Equal(D(Rule(g), mine, released), D(Rule(g), off, released));
        Assert.Equal(Verdict.Allowed, D(Rule(Group.Chest), off, released: true));
        Assert.Equal(Verdict.GroupOff, D(Rule(Group.Corpse), off, released: true));
    }

    private static Dictionary<string, object?> Scalars(PersonalSettings s) =>
        typeof(PersonalSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType.IsPrimitive || p.PropertyType == typeof(string) || p.PropertyType.IsEnum)
            .ToDictionary(p => p.Name, p => p.GetValue(s));

    // ---------------------------------------------------------------- where an enemy's drop comes from

    [Fact]
    public void A_drop_only_enemies_leave_is_from_enemy_one_others_leave_too_maybe()
    {
        var logs = Facts.I(12, "Material_T1_Wood_Logs", "Materials");
        string[] genericComps = ["AttachToSurface", "ClientInteractionOffer", "DestroyOnLoot", "DoNotSave", "Gravity",
                                 "InteractionOfferRuntime", "InventoryEmptyState", "PickupItemModelSetup", "ModelComponent"];
        // the fog nest drone's Archaic Essence orb: only the drone drops it (its template names Wood Logs, a stand-in)
        var orb = Facts.T("LootPickup_Gravity_FogNestResource_T1", ["PickupItem", "DestroyOnLoot", "InteractionOfferRuntime", "Gravity"],
            yield: [12]);
        var drone = Facts.T("Enemy_Fogger_FogNestDrone_T1", [.. Facts.Enemy, "ResourceNodePickupDrops"], drops: [orb.Guid]);
        // the generic drop a Shroud heavy leaves, which trees drop too
        var generic = Facts.T("Base_LootPickup_Generic_Gravity", genericComps);
        var heavy = Facts.T("Enemy_Fogger_Heavy_Berserker", [.. Facts.Enemy, "Boss", "ResourceNodePickupDrops"], drops: [generic.Guid]);
        var tree = Facts.T("Scatter_Loot_Tree_01", ["Destructible", "MiningNode", "ResourceNodePickupDrops"], drops: [generic.Guid]);
        // what only a tree drops, and what only a development enemy or a villager drops: no enemy drop
        var stick = Facts.T("LootPickup_Gravity_Stick", ["PickupItem", "DestroyOnLoot", "InteractionOfferRuntime", "Gravity"], yield: [12]);
        var testEnemy = Facts.T("Enemy_Fog_CritterQueen_TESTING_ONLY", Facts.Enemy, drops: [stick.Guid]);
        var bush = Facts.T("Scatter_Loot_Bush_01", ["Destructible", "MiningNode"], drops: [stick.Guid]);
        var gift = Facts.T("LootPickup_Gravity_Gift", ["PickupItem", "DestroyOnLoot", "InteractionOfferRuntime", "Gravity"], yield: [12]);
        var villager = Facts.T("NPC_Villager_Test", [.. Facts.Enemy, "ActiveNpcState"], drops: [gift.Guid]);
        var c = Facts.Run([orb, drone, generic, heavy, tree, stick, testEnemy, bush, gift, villager], [logs]);

        Assert.Equal((Group.Ground, TemplateFlags.FromEnemy), Of(Facts.Rule(c, orb)));
        Assert.Equal((Group.Ground, TemplateFlags.Generic | TemplateFlags.MaybeFromEnemy), Of(Facts.Rule(c, generic)));
        Assert.Equal((Group.Ground, TemplateFlags.None), Of(Facts.Rule(c, stick)));
        Assert.Equal((Group.Ground, TemplateFlags.None), Of(Facts.Rule(c, gift)));
        Assert.True(TemplateRules.IsEnemy(heavy));
        Assert.False(TemplateRules.IsEnemy(villager));
        Assert.False(TemplateRules.IsEnemy(tree));

        // the generic drop judged by the item the game gave it keeps the flag: a collection piece or stone too
        var items = ItemTable.Parse(new StringReader(ItemsText +
            "9\tBuild_TerrainMaterial_T1_Stone\tStone\tStein\t1\tMaterials\tMaterials\n" +
            "10\tCollection_Test_Statue_Piece\tStatue Piece\t\t1\tCollectibles\tCollectibles\n"));
        var rule = Facts.Rule(c, generic)!;
        Assert.Equal((Group.Ground, TemplateFlags.Generic | TemplateFlags.MaybeFromEnemy), Of(GenericDrops.Live(rule, 7, items, Quest())));
        Assert.Equal((Group.Ground, TemplateFlags.Generic | TemplateFlags.Stone | TemplateFlags.MaybeFromEnemy),
            Of(GenericDrops.Live(rule, 9, items, Quest())));
        Assert.Equal((Group.Collectible, TemplateFlags.Generic | TemplateFlags.MaybeFromEnemy), Of(GenericDrops.Live(rule, 10, items, Quest())));

        // the fixture form and the dump name the flags
        var table = TemplateTable.Parse(new StringReader($"{orb.Guid}\tground\tfromenemy\tOrb\t12\n{generic.Guid}\tground\tgeneric,maybeenemy\tG\t\n"));
        Assert.True(table.TryGet(orb.Guid, out var o) && o.Flags == TemplateFlags.FromEnemy);
        Assert.True(table.TryGet(generic.Guid, out var g) && g.Flags == (TemplateFlags.Generic | TemplateFlags.MaybeFromEnemy));
        Assert.Equal("generic,fromenemy,maybeenemy",
            ClassificationDump.Flags(TemplateFlags.Generic | TemplateFlags.FromEnemy | TemplateFlags.MaybeFromEnemy));

        static (Group, TemplateFlags) Of(TemplateRule? r) => (r!.Group, r.Flags);
    }

    // ---------------------------------------------------------------- the window

    [Theory]
    [InlineData(false, "older server still uses")]
    [InlineData(true, "älterer Server nutzt")]
    public void Resting_notes_do_not_claim_old_servers_ignore_the_saved_settings(bool german, string warning)
    {
        // 0.2.19's reply omits the new key: its effective value is false, not the player's saved true.
        var oldServer = KilnAutoLoot.Net.SettingsJson.Read("{\"smash\":true}")!;
        Assert.False(oldServer.CorpsesOnly);
        Assert.True(oldServer.Smash);
        Assert.Contains(warning, Texts.Get("corpsesOnlyRests", german));
        Assert.Contains(warning, Texts.Get("corpsesOnlyRestsHelp", german));
        Assert.Contains(Texts.Label("corpsesOnly", german), Texts.Get("corpsesOnlyRestsHelp", german));
    }

    [Fact]
    public void The_window_greys_out_what_corpses_only_decides_and_nothing_else()
    {
        var personal = SettingCatalog.All.Where(s => s.Owner == SettingOwner.Personal).Select(s => s.Key).ToHashSet();
        Assert.All(SettingCatalog.CorpsesOnlyDecides, k => Assert.Contains(k, personal));
        // every pickup and container group, smashing, and the radii of the groups it leaves
        foreach (var key in new[] { "groundLoot", "stones", "oldBooks", "collectibles", "plants", "critters", "crops", "cropsInBase",
                     "animalProduce", "fish", "chests", "smash", "smashBuildables", "fellTrees", "smashHives", "groundRadius",
                     "chestsRadius" })
            Assert.Contains(key, SettingCatalog.CorpsesOnlyDecides);
        // what still counts for corpses stays editable, and the switch itself of course
        foreach (var key in new[] { "corpsesOnly", "looting", "radius", "takeInPlace", "bosses", "elites", "corpsesRadius", "openDelay",
                     "leaveQuestItems", "visibleOnly", "skipList", "onlyList", "itemFilter", "minGearRarity", "enemyPause" })
            Assert.DoesNotContain(key, SettingCatalog.CorpsesOnlyDecides);
        Assert.False(SettingCatalog.RestsWhileCorpsesOnly("groundLoot", new PersonalSettings()));
        Assert.True(SettingCatalog.RestsWhileCorpsesOnly("groundLoot", new PersonalSettings { CorpsesOnly = true }));
        // near the top: the first page, right under the auto loot switch, a check box
        var first = SettingCatalog.Pages[0].Groups[0].Settings;
        Assert.Equal(["looting", "corpsesOnly"], first.Take(2).Select(s => s.Key));
        Assert.Equal(WidgetKind.Bool, first[1].Kind);
        Assert.Equal("Loot corpses only", Texts.Label("corpsesOnly", false));
        Assert.Contains("Empties defeated enemies and takes what they drop; leaves everything else.", Texts.Help("corpsesOnly", false));
        Assert.Equal("Nur Leichen plündern", Texts.Label("corpsesOnly", true));
        Assert.NotEqual("corpsesOnlyRests", Texts.Get("corpsesOnlyRests", true));
        Assert.NotEqual("corpsesOnlyRestsHelp", Texts.Get("corpsesOnlyRestsHelp", false));
        Assert.False(new PersonalSettings().CorpsesOnly);   // off by default
    }
}
