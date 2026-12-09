// SPDX-License-Identifier: MIT
// Opt-in LootSkippedInBase: inside an active player Flame Altar build zone, items on the Skip list are still looted
// (bushes, crops, ground drops, chests, corpses, unread piles, walk-over holds and pulls), while targets outside bases,
// abandoned altars, Only mode, gather focus, minimum gear rarity, quest items, group switches and bag rules still decide.
using System.Numerics;
using System.Reflection;
using Kiln;
using KilnAutoLoot.Client;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Offline.LootServerTests;
using KilnAutoLoot.Server;
using Xunit;
using Texts = KilnAutoLoot.Core.Texts;

namespace KilnAutoLoot.Offline.Server;

public sealed class SkipInBaseTests
{
    private const uint Twigs = 1, Stone = 2, PlantFibre = 3, QuestKey = 4, Apple = 6, Flint = 7;

    private static PlayerLoot MakePlayer(uint id, PersonalSettings settings, ItemFilter filter) =>
        new(new EntityId(id), new FakeClock()) { Settings = settings, Filter = filter };

    private static ItemFilter SkipFilter(params uint[] ids) =>
        new(FilterMode.Skip, new IgnoreList("", ItemTable.Empty()).WithIds(ids), new IgnoreList("", ItemTable.Empty()), 0);

    private static ItemFilter OnlyFilter(uint[] onlyIds, uint[] skipIds) =>
        new(FilterMode.Only, new IgnoreList("", ItemTable.Empty()).WithIds(skipIds),
            new IgnoreList("", ItemTable.Empty()).WithIds(onlyIds), 0);

    [Fact]
    public void Default_false_keeps_skipped_plants_drops_and_containers_skipped_inside_flame_altar()
    {
        var rig = new LoopRig(s =>
        {
            s.SkipList = "=Material_PlantFibre, =Material_T1_Twigs, =Material_T1_Stone";
            s.OpenDelay = 0f;
            s.Radius = 30f;
        });
        rig.Game.AddAltarBase(0, 0, 0, half: 20f);
        rig.Game.PlayerList[0] = rig.Game.PlayerList[0] with { NearBase = true };

        var bush = rig.Game.Add(LoopRig.Bush, 2, LoopRig.OfferInv);
        bush.Offer = new Offer(true, false, 9);
        var twig = rig.Game.Add(LoopRig.Twig, 3, [], pickupItem: Twigs);
        var chest = rig.Game.Add(LoopRig.Chest, 4, [LootLoop.InventoryComponent]);
        chest.Slots = [new ContainerSlot(1, Stone, 2), new ContainerSlot(2, Flint, 1)];

        rig.Loop.Scan();
        rig.ScanAfter(LootLoop.ScanEveryMs);

        Assert.Empty(rig.Game.Loots);
        Assert.DoesNotContain(rig.Game.Moves, m => m.From == chest.Id && m.Slot == 1);
        Assert.Contains(rig.Game.Moves, m => m.From == chest.Id && m.Slot == 2);
        Assert.DoesNotContain(bush.Id, rig.Game.Interacts.Select(i => i.Host));
        Assert.Contains(rig.Notices, n => n.Msg.Kind == NoticeKind.LeftBehind && n.Msg.ItemId == Stone);
        Assert.Contains(rig.Notices, n => n.Msg.Kind == NoticeKind.LeftBehind && n.Msg.ItemId == PlantFibre);
        Assert.Contains(rig.Notices, n => n.Msg.Kind == NoticeKind.LeftBehind && n.Msg.ItemId == Twigs);
    }

    [Fact]
    public void Enabled_true_loots_skipped_plants_and_crops_inside_altar_but_keeps_outside_and_abandoned_skipped()
    {
        var rig = new LoopRig(
            s =>
            {
                s.SkipList = "=Material_PlantFibre";
                s.LootSkippedInBase = true;
                s.CropsInBase = true;
                s.Crops = true;
                s.Plants = true;
                s.OpenDelay = 0f;
                s.Radius = 50f;
            },
            server: new ServerSettings { CounterLog = true });
        // Active altar covers [-10, 10] on X, Y, Z; abandoned altar covers [20, 30]. Player stands at 0 (nearBase true)
        // with 50 m reach so targets outside the active altar would be fooled by a player-only base check.
        rig.Game.AddAltarBase(0, 0, 0, half: 10f, abandoned: false);
        rig.Game.AddAltarBase(25, 0, 0, half: 5f, abandoned: true);
        rig.Game.PlayerList[0] = rig.Game.PlayerList[0] with { NearBase = true };

        var bushEdge = rig.Game.Add(LoopRig.Bush, 10, LoopRig.OfferInv);      // exact boundary: inside active altar
        var cropIn = rig.Game.Add(LoopRig.Crop, 3, LoopRig.OfferInv);         // farm crop inside active altar
        var algaeIn = rig.Game.Add(LoopRig.Algae, 4, LoopRig.OfferInv);       // grown plant inside active altar
        var bushOut = rig.Game.Add(LoopRig.Bush, 11, LoopRig.OfferInv);       // 1 m outside altar bounds
        var bushAbandoned = rig.Game.Add(LoopRig.Bush, 25, LoopRig.OfferInv); // inside abandoned altar

        rig.Loop.Scan();

        Assert.Contains(rig.Game.Loots, l => l.Host == bushEdge.Id);
        Assert.Contains(rig.Game.Loots, l => l.Host == cropIn.Id);
        Assert.Contains(rig.Game.Loots, l => l.Host == algaeIn.Id);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == bushOut.Id);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == bushAbandoned.Id);
        Assert.Contains(rig.CounterLines, l => l.Contains("left Scatter_Loot_PlantFibre_Test: it gives Plant Fiber"));
    }

    [Fact]
    public void Group_switches_cropsInBase_and_plants_still_block_skipped_targets_inside_altar()
    {
        var rig = new LoopRig(s =>
        {
            s.SkipList = "=Material_PlantFibre";
            s.LootSkippedInBase = true;
            s.CropsInBase = false;
            s.Plants = false;
            s.OpenDelay = 0f;
        });
        rig.Game.AddAltarBase(0, 0, 0, half: 20f);
        rig.Game.PlayerList[0] = rig.Game.PlayerList[0] with { NearBase = true };

        var bush = rig.Game.Add(LoopRig.Bush, 2, LoopRig.OfferInv);
        var crop = rig.Game.Add(LoopRig.Crop, 3, LoopRig.OfferInv);

        rig.Loop.Scan();

        Assert.Empty(rig.Game.Loots);
        Assert.Equal(2, rig.Loop.Counters.GroupOff);
        Assert.Equal(0, rig.Loop.Counters.YieldSkipped);
        Assert.Equal(0, rig.Game.AltarBaseChecks);
        Assert.DoesNotContain(bush.Id, rig.Game.Interacts.Select(i => i.Host));
        Assert.DoesNotContain(crop.Id, rig.Game.Interacts.Select(i => i.Host));
    }

    [Fact]
    public void Enabled_true_loots_skipped_ground_pickups_updated_templates_flowers_and_generic_drops_by_position()
    {
        var rig = new LoopRig(s =>
        {
            s.SkipList = "=Material_T1_Twigs, =Food_Apple, =Material_T1_Stone";
            s.LootSkippedInBase = true;
            s.OpenDelay = 0f;
            s.Radius = 40f;
        });
        rig.Game.UpdatedBuild();
        rig.Game.AddAltarBase(0, 0, 0, half: 10f);

        var twigIn = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 0);                 // template item Twigs (1)
        var mushroomIn = rig.Game.Add(LoopRig.Mushroom, 3, [LootLoop.InventoryComponent], pickupItem: Stone);
        var flowerIn = rig.Game.Add(LoopRig.Flower, 4, [LootLoop.InventoryComponent], pickupItem: Twigs);
        var genericIn = rig.Game.Add(LoopRig.Generic, 5, [], pickupItem: Apple);
        var twigOut = rig.Game.Add(LoopRig.Twig, 15, [], pickupItem: 0);

        rig.Loop.Scan();

        Assert.Contains(rig.Game.Loots, l => l.Host == twigIn.Id);
        Assert.Contains(rig.Game.Loots, l => l.Host == mushroomIn.Id);
        Assert.Contains(rig.Game.Loots, l => l.Host == flowerIn.Id);
        Assert.Contains(rig.Game.Loots, l => l.Host == genericIn.Id);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == twigOut.Id);
        Assert.DoesNotContain(rig.Notices, n => n.Msg.ItemId is Apple or Stone);
        Assert.Contains(rig.Notices, n => n.Msg.Kind == NoticeKind.LeftBehind && n.Msg.ItemId == Twigs);
        Assert.Equal(1, rig.Loop.Counters.YieldSkipped);

        // Fixed pickup with inventory whose carried item (Flint) differs from its template yield (Flower): skipped via PickupTarget
        var rig2 = new LoopRig(s =>
        {
            s.SkipList = "=Flint";
            s.LootSkippedInBase = true;
            s.OpenDelay = 0f;
            s.Radius = 40f;
        });
        rig2.Game.AddAltarBase(0, 0, 0, half: 10f);
        var flowerIn2 = rig2.Game.Add(LoopRig.Flower, 3, [LootLoop.InventoryComponent], pickupItem: Flint);
        var flowerOut2 = rig2.Game.Add(LoopRig.Flower, 15, [LootLoop.InventoryComponent], pickupItem: Flint);
        rig2.Loop.Scan();
        Assert.Contains(rig2.Game.Loots, l => l.Host == flowerIn2.Id);
        Assert.DoesNotContain(rig2.Game.Loots, l => l.Host == flowerOut2.Id);
        Assert.Equal(1, rig2.Loop.Counters.SkippedPickups);
    }

    [Fact]
    public void Chests_corpses_unread_piles_and_corpsesOnly_respect_altar_bounds_quest_items_and_bag_rules()
    {
        var rig = new LoopRig(
            s =>
            {
                s.SkipList = "=Material_T1_Twigs, =Material_T1_Stone, =Food_Apple, =Quest_Key";
                s.LootSkippedInBase = true;
                s.LeaveQuestItems = true;
                s.CarryLimits = "=Material_T1_Stone:2";
                s.KeepFreeSlots = 1;
                s.OpenDelay = 0f;
                s.Radius = 40f;
            },
            quest: [QuestKey]);
        rig.Game.AddAltarBase(0, 0, 0, half: 10f);
        rig.Game.FreeSlotCount = 3;   // KeepFreeSlots = 1 leaves 2 free slots: enough for Twigs and Bones (2 items)
        rig.Game.BagSlots = [new BagSlot(Stone, 1, Backpack: true)];

        // Chest inside altar: Twigs (skipped -> take), QuestKey (quest + skipped -> keep), Stone x3 (carry limit 2 -> take 1)
        var chestIn = rig.Game.Add(LoopRig.Chest, 2, [LootLoop.InventoryComponent]);
        chestIn.Slots = [new ContainerSlot(10, Twigs, 2), new ContainerSlot(11, QuestKey, 1), new ContainerSlot(12, Stone, 3)];

        // Chest outside altar: Twigs still kept
        var chestOut = rig.Game.Add(LoopRig.Chest, 15, [LootLoop.InventoryComponent]);
        chestOut.Slots = [new ContainerSlot(20, Twigs, 2)];

        rig.Loop.Scan();
        rig.ScanAfter(LootLoop.ScanEveryMs);

        Assert.Contains(rig.Game.Moves, m => m.From == chestIn.Id && m.Slot == 10);
        Assert.DoesNotContain(rig.Game.Moves, m => m.From == chestIn.Id && m.Slot == 11);
        var stoneIdx = rig.Game.Moves.FindIndex(m => m.From == chestIn.Id && m.Slot == 12);
        Assert.True(stoneIdx >= 0);
        Assert.Equal(1, rig.Game.MoveCounts[stoneIdx]);
        Assert.DoesNotContain(rig.Game.Moves, m => m.From == chestOut.Id && m.Slot == 20);

        // Unread creature piles (Bones gives Apple + Flint): looted inside altar even with Apple skipped, left outside
        var stackedItems = ItemTable.FromRows(Fixtures.Items().All.Select(r => r.Id switch
        {
            Apple => r with { OriginalMaxStack = 20 },
            Flint => r with { OriginalMaxStack = 30 },
            _ => r,
        }));
        var pileRig = new LoopRig(
            s =>
            {
                s.SkipList = "=Food_Apple";
                s.LootSkippedInBase = true;
                s.KeepFreeSlots = 1;
                s.OpenDelay = 0f;
                s.Radius = 40f;
            },
            items: stackedItems);
        pileRig.Game.AddAltarBase(0, 0, 0, half: 10f);
        pileRig.Game.FreeSlotCount = 3;   // 2 usable slots: enough for Apple + Flint
        var pileIn = pileRig.Game.Add(LoopRig.Bones, 3, [LootLoop.OfferComponent]);
        pileIn.Slots = null;
        var pileOut = pileRig.Game.Add(LoopRig.Bones, 16, [LootLoop.OfferComponent]);
        pileOut.Slots = null;
        var pileEmptyIn = pileRig.Game.Add(LoopRig.Bones, 4, LoopRig.OfferInv);
        pileEmptyIn.Slots = [];

        pileRig.Loop.Scan();
        pileRig.ScanAfter(LootLoop.ScanEveryMs);

        Assert.Contains(pileRig.Game.Loots, l => l.Host == pileIn.Id);
        Assert.Contains(pileRig.Game.Loots, l => l.Host == pileEmptyIn.Id);
        Assert.DoesNotContain(pileRig.Game.Loots, l => l.Host == pileOut.Id);
    }

    [Fact]
    public void Corpses_only_keeps_wild_targets_off_while_taking_skipped_corpse_loot_inside_altar()
    {
        var rig = new LoopRig(s =>
        {
            s.SkipList = "=Flint, =Material_PlantFibre";
            s.LootSkippedInBase = true;
            s.CorpsesOnly = true;
            s.OpenDelay = 0f;
            s.Radius = 40f;
        });
        rig.Game.AddAltarBase(0, 0, 0, half: 10f);

        var bushIn = rig.Game.Add(LoopRig.Bush, 2, LoopRig.OfferInv);
        var corpseIn = rig.Game.Add(LoopRig.Corpse, 3, [LootLoop.InventoryComponent]);
        corpseIn.Slots = [new ContainerSlot(1, Flint, 3)];
        var corpseOut = rig.Game.Add(LoopRig.Corpse, 15, [LootLoop.InventoryComponent]);
        corpseOut.Slots = [new ContainerSlot(2, Flint, 3)];

        rig.Loop.Scan();
        rig.ScanAfter(LootLoop.ScanEveryMs);

        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == bushIn.Id);
        Assert.Contains(rig.Game.Loots, l => l.Host == corpseIn.Id);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == corpseOut.Id);
        Assert.DoesNotContain(rig.Game.Moves, m => m.From == corpseOut.Id && m.Slot == 2);
    }

    [Fact]
    public void Only_mode_and_gather_focus_are_never_overridden_inside_altar_base()
    {
        var rig = new LoopRig(s =>
        {
            s.ItemFilter = FilterMode.Only;
            s.OnlyList = "=Material_T1_Stone";
            s.SkipList = "=Material_T1_Twigs, =Material_PlantFibre";
            s.LootSkippedInBase = true;
            s.OpenDelay = 0f;
        });
        rig.Game.AddAltarBase(0, 0, 0, half: 20f);

        var bush = rig.Game.Add(LoopRig.Bush, 2, LoopRig.OfferInv);
        var twig = rig.Game.Add(LoopRig.Twig, 3, [], pickupItem: Twigs);
        var stone = rig.Game.Add(LoopRig.Twig, 4, [], pickupItem: Stone);
        var chest = rig.Game.Add(LoopRig.Chest, 5, [LootLoop.InventoryComponent]);
        chest.Slots = [new ContainerSlot(1, Twigs, 2), new ContainerSlot(2, Stone, 2)];

        rig.Loop.Scan();
        rig.ScanAfter(LootLoop.ScanEveryMs);

        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == bush.Id);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == twig.Id);
        Assert.Contains(rig.Game.Loots, l => l.Host == stone.Id);
        Assert.DoesNotContain(rig.Game.Moves, m => m.From == chest.Id && m.Slot == 1);
        Assert.Contains(rig.Game.Moves, m => m.From == chest.Id && m.Slot == 2);
        Assert.Equal(0, rig.Game.AltarBaseChecks);

        // Now switch back to Skip mode with gather focus on Stone
        var next = new PersonalSettings
        {
            ItemFilter = FilterMode.Skip,
            SkipList = "=Material_T1_Twigs",
            LootSkippedInBase = true,
            OpenDelay = 0f,
        };
        rig.Loop.SetPersonal(rig.Player, next);
        rig.Loop.TookByHand(rig.Player, Stone);
        Assert.Equal(Stone, rig.Loop.Command(rig.Player, CommandKind.ToggleFocus).Focus);

        var chest2 = rig.Game.Add(LoopRig.Chest, 6, [LootLoop.InventoryComponent]);
        chest2.Slots = [new ContainerSlot(10, Twigs, 1)];
        rig.ScanAfter(LootLoop.ScanEveryMs);
        rig.ScanAfter(LootLoop.ScanEveryMs);

        Assert.DoesNotContain(rig.Game.Moves, m => m.From == chest2.Id && m.Slot == 10);
        Assert.Equal(0, rig.Game.AltarBaseChecks);
    }

    [Fact]
    public void Min_gear_rarity_still_keeps_skipped_low_rarity_gear_inside_altar()
    {
        var items = ItemTable.Parse(new StringReader(
            Fixtures.ItemsText + "9\tSword_Test\tTest Sword\t\t1\tWeapons\tWeapons\n"));
        var rig = new LoopRig(
            s =>
            {
                s.SkipList = "=Sword_Test";
                s.LootSkippedInBase = true;
                s.MinGearRarity = GearRarity.Rare;
                s.OpenDelay = 0f;
            },
            items: items);
        rig.Game.AddAltarBase(0, 0, 0, half: 20f);

        var commonDrop = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 9);
        commonDrop.Rarity = (int)GearRarity.Common;
        var rareDrop = rig.Game.Add(LoopRig.Twig, 3, [], pickupItem: 9);
        rareDrop.Rarity = (int)GearRarity.Rare;

        rig.Loop.Scan();

        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == commonDrop.Id);
        Assert.Contains(rig.Game.Loots, l => l.Host == rareDrop.Id);
    }

    [Fact]
    public void Pickup_hold_and_pull_hold_release_skipped_drops_inside_altar_but_still_hold_outside_and_for_only()
    {
        bool InBase(WorldPosition at) => Math.Abs(at.X) <= 10 && Math.Abs(at.Y) <= 10 && Math.Abs(at.Z) <= 10;
        var asked = new List<EntityId>();
        var hold = new PickupHold(asked.Add, InBase);
        var s = new PersonalSettings { LootSkippedInBase = false };
        var p = MakePlayer(16, s, SkipFilter(Twigs));
        hold.Set(p, on: true);

        var inPos = new WorldPosition(3, 0, 0);
        var outPos = new WorldPosition(15, 0, 0);
        Assert.True(hold.Holds(p.Entity, Twigs, inPos));
        Assert.True(hold.Holds(p.Entity, Twigs, outPos));

        // Toggling LootSkippedInBase re-evaluates exposures and starts letting base drops through
        s.LootSkippedInBase = true;
        hold.Set(p, on: true);
        Assert.Equal([p.Entity], asked);
        Assert.False(hold.Holds(p.Entity, Twigs, inPos));
        Assert.True(hold.Holds(p.Entity, Twigs, outPos));
        Assert.True(hold.Holds(p.Entity, Twigs, null));   // missing position fails closed

        // GameCollects helper respects drop position inside vs outside altar
        var rig = new LoopRig(ps =>
        {
            ps.SkipList = "=Material_T1_Twigs";
            ps.LootSkippedInBase = true;
        });
        var dropIn = rig.Game.Add(LoopRig.Twig, 3, [], pickupItem: Twigs);
        var dropOut = rig.Game.Add(LoopRig.Twig, 15, [], pickupItem: Twigs);
        Assert.False(LootServer.HoldsCollected(rig.Loop, hold, p.Entity, dropIn.Id, dropIn.Position));
        Assert.True(LootServer.HoldsCollected(rig.Loop, hold, p.Entity, dropOut.Id, dropOut.Position));

        // Only mode still holds unlisted drops inside the base
        p.Filter = OnlyFilter([Stone], [Twigs]);
        hold.Set(p, on: true);
        Assert.True(hold.Holds(p.Entity, Twigs, inPos));

        // PullHold skips adding overrides inside altar when LootSkippedInBase is true, and restores once toggled on
        var pulls = new PullHold();
        var world = new FakePullWorld();
        world.Player(16, x: 0);
        world.Drop(100, taggedFor: 16, x: 2.0);
        s.LootSkippedInBase = false;
        p.Filter = SkipFilter(Twigs);
        hold.Set(p, on: true);

        pulls.Step(world, hold, _ => Twigs, nowMs: 0);
        world.GameStep(pulls);
        Assert.True(pulls.Keeps(new EntityId(100)));

        s.LootSkippedInBase = true;
        hold.Set(p, on: true);
        pulls.Step(world, hold, _ => Twigs, nowMs: PullHold.RestoreEveryMs);
        Assert.False(pulls.Keeps(new EntityId(100)));
        Assert.Equal((byte)0, world[100].Override);
    }

    [Fact]
    public void Settings_json_roundtrip_clamp_profiles_ui_and_locale_parity_cover_loot_skipped_in_base()
    {
        var original = new PersonalSettings { LootSkippedInBase = true, SkipList = "=Wildberry" };
        var json = SettingsJson.Write(original);
        Assert.Contains("\"lootSkippedInBase\":true", json);

        var parsed = SettingsJson.Read(json)!;
        Assert.True(parsed.LootSkippedInBase);

        var oldJson = """{"skipList":"=Wildberry"}""";
        var fromOld = SettingsJson.Read(oldJson)!;
        Assert.False(fromOld.LootSkippedInBase);

        var clamped = SettingsRules.Clamp(parsed, new ServerLimits());
        Assert.True(clamped.LootSkippedInBase);

        var filters = SettingCatalog.Pages.Single(p => p.Key == "filters").Settings.Select(x => x.Key).ToArray();
        Assert.Contains("lootSkippedInBase", filters);

        var en = Texts.Help("lootSkippedInBase", german: false);
        var de = Texts.Help("lootSkippedInBase", german: true);
        Assert.DoesNotContain("\u2014", en);
        Assert.DoesNotContain("\u2014", de);
        Assert.DoesNotContain("\u2014", Texts.Label("lootSkippedInBase", false));
        Assert.DoesNotContain("\u2014", Texts.Label("lootSkippedInBase", true));
        Assert.Equal("filters", Texts.SectionOf("lootSkippedInBase"));

        var book = ProfileBook.Seed(original, "Mine");
        var backBook = ProfileBook.FromJson(book.ToJson())!;
        Assert.Equal("mine", backBook.Active.Id);
        Assert.True(backBook.SettingsOf("mine")!.LootSkippedInBase);
    }

    [Fact]
    public void Joined_client_sync_and_f8_setting_values_preserve_loot_skipped_in_base()
    {
        var rig = new LoopRig();
        var edited = new PersonalSettings();
        Assert.False(SettingValues.GetBool(edited, "lootSkippedInBase"));
        SettingValues.Set(edited, "lootSkippedInBase", true);
        Assert.True(edited.LootSkippedInBase);

        var spec = SettingCatalog.All.Single(s => s.Key == "lootSkippedInBase");
        Assert.Equal(WidgetKind.Bool, spec.Kind);
        Assert.Equal(SettingOwner.Personal, spec.Owner);
        Assert.Equal("on", SettingValues.Describe(spec, edited, german: false));
        Assert.Equal("an", SettingValues.Describe(spec, edited, german: true));
        Assert.Contains(spec, SettingValues.Differing(new PersonalSettings(), edited));

        var wireJson = SettingsJson.Write(edited);
        rig.Loop.QueuePersonal(rig.Player, wireJson, []);
        Assert.Equal([(rig.Player, true)], rig.Loop.ApplyQueuedSettings());
        var effective = rig.Loop.SettingsOf(rig.Player);
        Assert.True(effective.LootSkippedInBase);

        var link = new SettingsLink(new LootServer(new Data()));
        link.SetInfo(new ServerInfoMsg(SettingsJson.Write(effective), "{}", 0, true, false, true, true, 0));
        Assert.True(link.Info!.Effective!.LootSkippedInBase);
        Assert.True(link.Effective(edited)!.LootSkippedInBase);
    }

    [Fact]
    public void AltarZones_pinning_caching_cleanup_exceptions_and_invalid_positions()
    {
        var available = true;
        var reads = 0;
        var bases = new List<PlayerBase>();
        Exception? fault = null;
        var zones = new AltarZones(() => available, () =>
        {
            reads++;
            if (fault is not null) throw fault;
            return bases;
        });

        // PinStep + Dispose with zero Contains calls: zero Build.Bases reads and zero allocations
        using (zones.PinStep()) { }
        var b0 = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 200; i++)
            using (zones.PinStep()) { }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - b0);
        Assert.Equal(0, reads);

        // NaN / Infinity positions never read bases and return false
        foreach (var bad in new[]
        {
            new WorldPosition(double.NaN, 0, 0),
            new WorldPosition(0, double.PositiveInfinity, 0),
            new WorldPosition(0, 0, double.NegativeInfinity),
        })
        {
            using var _ = zones.PinStep();
            Assert.False(zones.Contains(bad));
        }
        Assert.Equal(0, reads);

        // Capability off: zero reads, fails closed
        available = false;
        bases.Add(new PlayerBase(new EntityId(1), new WorldPosition(0, 0, 0), new Vector3(10, 10, 10), false));
        using (zones.PinStep()) Assert.False(zones.Contains(new WorldPosition(0, 0, 0)));
        Assert.Equal(0, reads);
        available = true;

        // Pinned step caches one Build.Bases read across multiple queries; abandoned altars are ignored
        bases.Clear();
        bases.Add(new PlayerBase(new EntityId(1), new WorldPosition(0, 0, 0), new Vector3(10, 10, 10), Abandoned: true));
        bases.Add(new PlayerBase(new EntityId(2), new WorldPosition(50, 0, 0), new Vector3(5, 5, 5), Abandoned: false));
        using (zones.PinStep())
        {
            Assert.False(zones.Contains(new WorldPosition(0, 0, 0)));
            Assert.True(zones.Contains(new WorldPosition(55, 5, -5)));
            Assert.False(zones.Contains(new WorldPosition(56, 0, 0)));
            Assert.Equal(1, reads);
        }

        // Mid-session altar placement and removal are seen immediately on the next step
        bases.Add(new PlayerBase(new EntityId(3), new WorldPosition(0, 0, 0), new Vector3(10, 10, 10), Abandoned: false));
        using (zones.PinStep()) Assert.True(zones.Contains(new WorldPosition(3, 0, 0)));
        Assert.Equal(2, reads);

        bases.Clear();   // empty Build.Bases returns false and is cached within the step
        using (zones.PinStep())
        {
            Assert.False(zones.Contains(new WorldPosition(3, 0, 0)));
            Assert.False(zones.Contains(new WorldPosition(50, 0, 0)));
            Assert.Equal(3, reads);
        }

        // Throwing Build.Bases fails closed and is capped to one attempt per pinned step, recovering next step
        foreach (var ex in new Exception[]
        {
            new KilnUnavailableException("kiln.build", "pending"),
            new BuildException("not ready", 1),
            new InvalidOperationException("no world"),
        })
        {
            fault = ex;
            var before = reads;
            using (zones.PinStep())
            {
                Assert.False(zones.Contains(new WorldPosition(0, 0, 0)));
                Assert.False(zones.Contains(new WorldPosition(50, 0, 0)));
            }
            Assert.Equal(before + 1, reads);
        }
        fault = null;
        bases.Add(new PlayerBase(new EntityId(4), new WorldPosition(0, 0, 0), new Vector3(8, 8, 8), Abandoned: false));
        using (zones.PinStep()) Assert.True(zones.Contains(new WorldPosition(8, 0, 0)));

        // Unpinned calls read fresh bounds without keeping stale state
        var unpinnedBefore = reads;
        Assert.True(zones.Contains(new WorldPosition(0, 0, 0)));
        bases.Clear();
        Assert.False(zones.Contains(new WorldPosition(0, 0, 0)));
        Assert.Equal(unpinnedBefore + 2, reads);
    }

    [Fact]
    public void Planted_berry_bush_inside_altar_follows_cropsInBase_when_loot_skipped_in_base_is_on()
    {
        // Plants = false, CropsInBase = true: planted bush (Grown) inside altar IS harvested even with yield skipped;
        // planted bush outside altar stays skipped; wild bush stays GroupOff.
        var rig = new LoopRig(s =>
        {
            s.SkipList = "=Material_PlantFibre";
            s.LootSkippedInBase = true;
            s.Plants = false;
            s.CropsInBase = true;
            s.Crops = true;
            s.OpenDelay = 0f;
            s.Radius = 40f;
        });
        rig.Game.AddAltarBase(0, 0, 0, half: 10f);
        rig.Game.PlayerList[0] = rig.Game.PlayerList[0] with { NearBase = true };

        var plantedIn = rig.Game.Add(LoopRig.Algae, 3, LoopRig.OfferInv);
        var plantedOut = rig.Game.Add(LoopRig.Algae, 15, LoopRig.OfferInv);
        var wildIn = rig.Game.Add(LoopRig.Bush, 4, LoopRig.OfferInv);

        rig.Loop.Scan();

        Assert.Contains(rig.Game.Loots, l => l.Host == plantedIn.Id);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == plantedOut.Id);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == wildIn.Id);

        // Plants = true, CropsInBase = false: planted bush inside altar stays unharvested (GroupOff, zero AltarBaseChecks)
        var rigOff = new LoopRig(s =>
        {
            s.SkipList = "=Material_PlantFibre";
            s.LootSkippedInBase = true;
            s.Plants = true;
            s.CropsInBase = false;
            s.OpenDelay = 0f;
        });
        rigOff.Game.AddAltarBase(0, 0, 0, half: 10f);
        rigOff.Game.PlayerList[0] = rigOff.Game.PlayerList[0] with { NearBase = true };
        var plantedOff = rigOff.Game.Add(LoopRig.Algae, 3, LoopRig.OfferInv);
        var cropOff = rigOff.Game.Add(LoopRig.Crop, 4, LoopRig.OfferInv);

        rigOff.Loop.Scan();

        Assert.Empty(rigOff.Game.Loots);
        Assert.Equal(2, rigOff.Loop.Counters.GroupOff);
        Assert.Equal(0, rigOff.Game.AltarBaseChecks);
        Assert.DoesNotContain(plantedOff.Id, rigOff.Game.Interacts.Select(i => i.Host));
        Assert.DoesNotContain(cropOff.Id, rigOff.Game.Interacts.Select(i => i.Host));
    }

    [Fact]
    public void Toggling_lootSkippedInBase_off_inside_base_reapplies_pickup_hold_and_pull_hold()
    {
        bool InBase(WorldPosition at) => Math.Abs(at.X) <= 10 && Math.Abs(at.Y) <= 10 && Math.Abs(at.Z) <= 10;
        var asked = new List<EntityId>();
        var hold = new PickupHold(asked.Add, InBase);
        var rig = new LoopRig(ps =>
        {
            ps.SkipList = "=Material_T1_Twigs";
            ps.LootSkippedInBase = true;
            ps.FellTrees = true;
            ps.TreesWithSkipped = SkippedTrees.CutDown;
        });
        var p = rig.Loop.Players[rig.Player];
        var dropIn = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: Twigs);
        hold.Set(p, on: true);

        var pulls = new PullHold();
        var world = new FakePullWorld();
        world.Player(rig.Player.Value, x: 0);
        world.Drop(dropIn.Id.Value, taggedFor: rig.Player.Value, x: 2.0);

        // While LootSkippedInBase = true, drop inside base is allowed through and not pulled-held
        Assert.False(hold.Holds(p.Entity, Twigs, dropIn.Position));
        pulls.Step(world, hold, _ => Twigs, nowMs: 0);
        Assert.False(pulls.Keeps(dropIn.Id));
        Assert.Equal(rig.Player.Value, world[dropIn.Id.Value].Tag);

        // Toggle LootSkippedInBase back off (simulating SetPersonal / Recompute)
        rig.Loop.SetPersonal(rig.Player, new PersonalSettings
        {
            SkipList = "=Material_T1_Twigs",
            LootSkippedInBase = false,
            FellTrees = true,
            TreesWithSkipped = SkippedTrees.CutDown,
        });
        hold.Set(p, on: true);
        Assert.Equal([p.Entity], asked);
        Assert.True(hold.Holds(p.Entity, Twigs, dropIn.Position));
        Assert.True(LootServer.HoldsCollected(rig.Loop, hold, p.Entity, dropIn.Id, null));

        // OnPickingUp handler also blocks walk-over pickup (including null e.Position fallback via GroundEntity)
        var server = new LootServer(rig.Data);
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(LootServer).GetField("_loop", PrivateInstance)!.SetValue(server, rig.Loop);
        typeof(LootServer).GetField("_hold", PrivateInstance)!.SetValue(server, hold);
        typeof(LootServer).GetField("_nextHeldLine", PrivateInstance)!.SetValue(server, long.MaxValue);
        var onPickingUp = typeof(LootServer).GetMethod("OnPickingUp", PrivateInstance)!.CreateDelegate<Action<ItemPickingUpEvent>>(server);

        var evNullPos = new ItemPickingUpEvent(new DecisionId(1, 1),
            new EventEntityKey(p.Entity.Value, false, 0, 1, 1, 1),
            new EventEntityKey(dropIn.Id.Value, false, 0, 2, 0, 0),
            new ItemId(Twigs), 1, null, 1);
        onPickingUp(evNullPos);
        Assert.True(evNullPos.Canceled);

        // PullHold immediately re-applies exclude override when LootSkippedInBase turns off
        pulls.Step(world, hold, _ => Twigs, nowMs: PullHold.RestoreEveryMs);
        world.GameStep(pulls);
        Assert.True(pulls.Keeps(dropIn.Id));
        Assert.Equal((byte)1, world[dropIn.Id.Value].Override);

        // When LootSkippedInBase is true and OnPickingUp gets null e.Position, GroundEntity's base position lets it through
        rig.Loop.SetPersonal(rig.Player, new PersonalSettings
        {
            SkipList = "=Material_T1_Twigs",
            LootSkippedInBase = true,
            FellTrees = true,
            TreesWithSkipped = SkippedTrees.CutDown,
        });
        hold.Set(p, on: true);
        var evAllowedNullPos = new ItemPickingUpEvent(new DecisionId(2, 1),
            new EventEntityKey(p.Entity.Value, false, 0, 1, 1, 1),
            new EventEntityKey(dropIn.Id.Value, false, 0, 2, 0, 0),
            new ItemId(Twigs), 1, null, 2);
        onPickingUp(evAllowedNullPos);
        Assert.False(evAllowedNullPos.Canceled);
    }

    [Fact]
    public void Non_skipped_items_empty_skip_list_and_disabled_setting_do_zero_altar_base_checks()
    {
        var rigDisabled = new LoopRig(s =>
        {
            s.SkipList = "=Material_PlantFibre, =Material_T1_Twigs, =Material_T1_Stone";
            s.LootSkippedInBase = false;
            s.OpenDelay = 0f;
        });
        rigDisabled.Game.AddAltarBase(0, 0, 0, half: 20f);
        rigDisabled.Game.Add(LoopRig.Bush, 2, LoopRig.OfferInv);
        rigDisabled.Game.Add(LoopRig.Twig, 3, [], pickupItem: Twigs);
        var chestDisabled = rigDisabled.Game.Add(LoopRig.Chest, 4, [LootLoop.InventoryComponent]);
        chestDisabled.Slots = [new ContainerSlot(1, Stone, 2)];
        rigDisabled.Loop.Scan();
        rigDisabled.ScanAfter(LootLoop.ScanEveryMs);
        Assert.Equal(0, rigDisabled.Game.AltarBaseChecks);

        var rigNonSkipped = new LoopRig(s =>
        {
            s.SkipList = "=Food_Apple";
            s.LootSkippedInBase = true;
            s.OpenDelay = 0f;
        });
        rigNonSkipped.Game.AddAltarBase(0, 0, 0, half: 20f);
        rigNonSkipped.Game.Add(LoopRig.Bush, 2, LoopRig.OfferInv);
        rigNonSkipped.Game.Add(LoopRig.Twig, 3, [], pickupItem: Twigs);
        var chestNonSkipped = rigNonSkipped.Game.Add(LoopRig.Chest, 4, [LootLoop.InventoryComponent]);
        chestNonSkipped.Slots = [new ContainerSlot(1, Stone, 2), new ContainerSlot(2, Flint, 1)];
        rigNonSkipped.Loop.Scan();
        rigNonSkipped.ScanAfter(LootLoop.ScanEveryMs);
        Assert.Equal(0, rigNonSkipped.Game.AltarBaseChecks);

        var rigEmptySkip = new LoopRig(s =>
        {
            s.SkipList = "";
            s.LootSkippedInBase = true;
            s.OpenDelay = 0f;
        });
        rigEmptySkip.Game.AddAltarBase(0, 0, 0, half: 20f);
        var chestEmpty = rigEmptySkip.Game.Add(LoopRig.Chest, 4, [LootLoop.InventoryComponent]);
        chestEmpty.Slots = [new ContainerSlot(1, Stone, 2)];
        rigEmptySkip.Loop.Scan();
        rigEmptySkip.ScanAfter(LootLoop.ScanEveryMs);
        Assert.Equal(0, rigEmptySkip.Game.AltarBaseChecks);
    }
}
