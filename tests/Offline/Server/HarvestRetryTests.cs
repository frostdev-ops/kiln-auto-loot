// SPDX-License-Identifier: MIT
// Proves and verifies two harvest-path fixes:
//   1. A DestroyOnLoot harvest target (Archaic Essence II fog-nest crystals, wild bushes, ripe crops, creature piles)
//      whose first loot-all rolled back (e.g. full bag: DestroyOnLoot.shouldDestroy stays 0) no longer stays locked
//      forever in AlreadyHarvested after room opens; it notifies InventoryFull, logs why it stood, and retries without
//      spamming (while standing harvest trees without DestroyOnLoot keep strict once-per-visit).
//   2. Player-planted refilling fruit/nut/coffee trees (InteractionLootRefill + InventorySetup + Destructible, no
//      DefaultInventory) are classified as grown refilling plants and harvested periodically from their live inventory.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class HarvestRetryTests
{
    private const uint ArchaicEssence2 = 1323406480;
    private const uint Apple = 6, Flint = 7;

    // Exact component sets from game build 27410843 (enshrouded_server.kfc).
    private static readonly string[] FognestComps =
    [
        "CheckPlayerInRange", "ClientInteractionOffer", "DefaultInventory", "DestroyOnLoot", "DestroyOnState",
        "Destructible", "InteractionOfferRuntime", "InteractionToggle", "ModelComponent", "ModelResource",
        "ServerToggleState", "SpawnEntityOnDestroy", "VfxComponent", "VfxComponentResource",
    ];

    private static readonly string[] RefillTreeComps =
    [
        "CheckPlayerInRange", "ClientInteractionOffer", "Destructible", "InteractionLock", "InteractionLootRefill",
        "InteractionOfferRuntime", "InventoryCraftingStock", "InventorySetup", "InventorySetupInit",
        "InventorySetupOverwrite", "MiningNode", "ModelComponent", "ModelResource", "ResourceNodePickupDrops",
        "UpgradeAnimation",
    ];

    private static readonly string[] RefillHazelnutComps = RefillTreeComps.Where(c => c != "UpgradeAnimation").ToArray();

    private static readonly string[] CheatRefillComps =
    [
        "CheckPlayerInRange", "ClientInteractionOffer", "Destructible", "InteractionLootRefill",
        "InteractionOfferRuntime", "InventorySetup", "InventorySetupInit", "InventorySetupOverwrite",
        "ModelComponent", "ModelResource",
    ];

    private static readonly string[] WaspHiveComps =
    [
        "CheckPlayerInRange", "ClientInteractionOffer", "DestroyOnState", "Destructible",
        "InteractionOfferRuntime", "InteractionToggle", "ModelComponent", "ModelResource",
        "ServerToggleState", "SpawnEntityOnDestroy",
    ];

    private static readonly string[] ShroudCapsuleComps =
    [
        "CheckPlayerInRange", "ClientInteractionOffer", "InteractionOfferRuntime", "InteractionToggle",
        "ModelComponent", "ModelResource", "ServerToggleState",
    ];

    private static FakeEntity AddFognestNode(LoopRig rig, double x = 3)
    {
        var node = rig.Game.Add(LoopRig.FogNest, x, [LootLoop.OfferComponent]);
        node.Offer = new Offer(true, false, 1);
        node.HasDefaultInventory = true;
        node.Taken = TakenState.NotTaken;   // active DestroyOnLoot with shouldDestroy == 0
        node.Slots = null;                  // no Inventory component (DefaultInventory only)
        return node;
    }

    // ---------------------------------------------------------------- Part 2A: failed HarvestOnce recovery

    [Fact]
    public void Fognest_node_tried_with_full_bag_is_retried_and_taken_once_bag_opens()
    {
        // Reproduces the reported Archaic Essence II bug: bag is full when the fog-nest node is first tried, so
        // immediate_loot_action rolls back (DestroyOnLoot.shouldDestroy stays 0). Then the player frees bag space
        // while staying near the node (so VisitTable.ReArmMs never triggers).
        var rig = new LoopRig(s => { s.OpenDelay = 1.0f; s.VisibleOnly = true; });
        rig.Game.FreeSlotCount = 0;
        var node = AddFognestNode(rig);

        // OpenDelay (1 s) -> Accept -> offer advances -> first Loot sent while bag is full (rolls back: NotTaken).
        rig.ScanFor(1200);
        Assert.Single(rig.Game.Interacts);
        node.Offer = new Offer(true, false, 2);
        rig.ScanAfter(100);
        Assert.Single(rig.Game.Loots);

        // Player stays next to the node for 4 s with bag still full, then opens inventory, frees a slot, and closes it.
        rig.ScanFor(4000);
        rig.Game.FreeSlotCount = 1;

        // Within a couple of seconds after room opens, Auto Loot must retry and take the node!
        rig.ScanFor(3000);
        Assert.True(rig.Game.Loots.Count >= 2,
            $"Expected retry loot after bag opened, but Loots={rig.Game.Loots.Count} (AlreadyHarvested={rig.Loop.Counters.AlreadyHarvested})");

        // Once the engine commits (DestroyOnLoot.shouldDestroy = 1 -> Taken), no further loots go out.
        var afterTake = rig.Game.Loots.Count;
        node.Taken = TakenState.Taken;
        rig.ScanFor(5000);
        Assert.Equal(afterTake, rig.Game.Loots.Count);
    }

    [Fact]
    public void Full_bag_failed_harvest_notifies_inventory_full_logs_reason_and_does_not_spam()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0, server: new ServerSettings { CounterLog = true });
        rig.Game.FreeSlotCount = 0;
        var node = AddFognestNode(rig);

        rig.ScanAfter(100);
        node.Offer = new Offer(true, false, 2);
        rig.ScanAfter(100);
        Assert.Single(rig.Game.Loots);

        // Keep bag full for 8 s: must NOT spam Loot every 100 ms, MUST raise InventoryFull notice, and MUST log why.
        rig.ScanFor(8000);
        Assert.Single(rig.Game.Loots);
        Assert.Contains(rig.Notices, n => n.Msg.Kind == NoticeKind.InventoryFull);
        Assert.Contains(rig.KeyLines, l => l.Contains("Fognest_Ressource_Destructible_Test") && l.Contains("bag full"));

        // "/autoloot near" also explains why the node stayed standing (even on a non-poll 100 ms scan).
        IReadOnlyList<string>? nearLog = null;
        rig.Loop.Explain(NearReport.Around(rig.Game, rig.Player, new WorldPosition(0, 0, 0), 20, [], (log, _) => nearLog = log));
        rig.ScanAfter(100);
        Assert.NotNull(nearLog);
        Assert.Contains(nearLog!, l => l.Contains("(bag full); waiting for room"));
    }

    [Fact]
    public void Bush_and_ripe_crop_also_recover_when_bag_opens_after_failed_harvest()
    {
        foreach (var template in new[] { LoopRig.Bush, LoopRig.Crop })
        {
            var rig = new LoopRig(s => s.OpenDelay = 0);
            rig.Game.FreeSlotCount = 0;
            var plant = rig.Game.Add(template, 3, [LootLoop.OfferComponent]);
            plant.Offer = new Offer(true, false, 1);
            plant.HasDefaultInventory = true;
            plant.Taken = TakenState.NotTaken;

            rig.ScanAfter(100);
            plant.Offer = new Offer(true, false, 2);
            rig.ScanAfter(100);
            Assert.Single(rig.Game.Loots);

            rig.ScanFor(3000);
            rig.Game.FreeSlotCount = 2;
            rig.ScanFor(2500);
            Assert.True(rig.Game.Loots.Count >= 2, $"Expected retry on {template}, Loots={rig.Game.Loots.Count}");
        }
    }

    [Fact]
    public void Full_bag_with_zero_free_slots_still_retries_periodically_for_partial_stack_room()
    {
        // Even with FreeSlotCount == 0, the player may spend part of an existing stack so the harvest now fits.
        var rig = new LoopRig(s => s.OpenDelay = 0);
        rig.Game.FreeSlotCount = 0;
        var node = AddFognestNode(rig);

        rig.ScanAfter(100);
        node.Offer = new Offer(true, false, 2);
        rig.ScanAfter(100);
        Assert.Single(rig.Game.Loots);

        // Wait 12 s (> HarvestCheckMs + HarvestBackoffMs = 11.5 s): exactly one periodic retry, no 10 Hz spam.
        rig.ScanFor(12_000);
        Assert.Equal(2, rig.Game.Loots.Count);
    }

    [Fact]
    public void Standing_harvest_tree_without_DestroyOnLoot_keeps_strict_once_per_visit()
    {
        // Wild hazelnut/coffee trees have no DestroyOnLoot (TakenState.Unknown): stay strictly once per visit.
        var rig = new LoopRig(s => s.OpenDelay = 0);
        var tree = rig.Game.Add(LoopRig.Bush, 3, LoopRig.OfferInv);
        tree.Offer = new Offer(true, false, 1);
        tree.Taken = TakenState.Unknown;

        rig.ScanAfter(100);
        tree.Offer = new Offer(true, false, 2);
        rig.ScanFor(20_000);

        Assert.Single(rig.Game.Loots);
        Assert.Empty(rig.Notices);
    }

    [Fact]
    public void Permanently_refused_harvest_with_free_slots_backs_off_instead_of_spamming()
    {
        // If another mod permanently cancels the LootEvent while the bag has free slots, retry at 1.5 s -> 5 s -> 10 s.
        var rig = new LoopRig(s => s.OpenDelay = 0);
        rig.Game.FreeSlotCount = 5;
        var node = AddFognestNode(rig);

        rig.ScanAfter(100);
        node.Offer = new Offer(true, false, 2);
        rig.ScanAfter(100);
        Assert.Single(rig.Game.Loots);   // t = 0

        rig.ScanFor(1000);
        Assert.Single(rig.Game.Loots);   // < 1.5 s: wait

        rig.ScanFor(600);
        Assert.Equal(2, rig.Game.Loots.Count);   // ~1.5 s: 2nd try

        rig.ScanFor(4000);
        Assert.Equal(2, rig.Game.Loots.Count);   // < 5 s backoff: no spam

        rig.ScanFor(1500);
        Assert.Equal(3, rig.Game.Loots.Count);   // ~6.5 s: 3rd try

        rig.ScanFor(8000);
        Assert.Equal(3, rig.Game.Loots.Count);   // < 10 s backoff: no spam

        rig.ScanFor(2500);
        Assert.Equal(4, rig.Game.Loots.Count);   // ~16.5 s: 4th try (10 s steady cadence)
    }

    // ---------------------------------------------------------------- Part 2B: Harvest/Collect template audit & PlayerPlanted_Refill trees

    [Fact]
    public void All_five_player_planted_refill_harvest_trees_are_classified_as_grown_refill_plants()
    {
        var trees = new[]
        {
            Facts.T("Scatter_Loot_DeepWoods_Hazelnut_d_nuts_harvest_Playerplanted_Refill", RefillHazelnutComps),
            Facts.T("Scatter_Loot_Desert_Above_Datepalm_01_e_fruits_harvest_PlayerPlanted_Refill", RefillTreeComps),
            Facts.T("Scatter_Loot_Wetland_Above_Bananaplant_01_e_fruits_harvest_PlayerPlanted_Refill", RefillTreeComps),
            Facts.T("Scatter_Loot_Wetland_Above_Coconutpalm_01_e_fruits_harvest_PlayerPlanted_Refill", RefillTreeComps),
            Facts.T("Scatter_Loot_Wetland_Coffeetree_d_fruits_harvest_Playerplanted_Refill", RefillTreeComps),
        };
        var growers = new[]
        {
            Facts.T("T2_Plant_Growth_Hazelnut_bush", ["Growth", "Upgrade"], new() { ["Upgrade.stages"] = trees[0].Guid.ToString() }),
            Facts.T("T4_Plant_Growth_DatePalm", ["Growth", "Upgrade"], new() { ["Upgrade.stages"] = trees[1].Guid.ToString() }),
            Facts.T("T6_Plant_Growth_Banana", ["Growth", "Upgrade"], new() { ["Upgrade.stages"] = trees[2].Guid.ToString() }),
            Facts.T("T6_Plant_Growth_Coconut", ["Growth", "Upgrade"], new() { ["Upgrade.stages"] = trees[3].Guid.ToString() }),
            Facts.T("T6_Plant_Growth_Coffee", ["Growth", "Upgrade"], new() { ["Upgrade.stages"] = trees[4].Guid.ToString() }),
        };

        var c = Facts.Run([.. trees, .. growers]);
        foreach (var t in trees)
        {
            var rule = Facts.Rule(c, t);
            Assert.NotNull(rule);
            Assert.Equal(Group.Plant, rule!.Group);
            Assert.True((rule.Flags & TemplateFlags.Grown) != 0, $"{t.Name} should carry Grown");
            Assert.True((rule.Flags & TemplateFlags.Refill) != 0, $"{t.Name} should carry Refill");
            // Never smashed as a wood tree either.
            Assert.False(c.Smash.ContainsKey(t.Guid), $"{t.Name} must not be smashed as a tree");
        }
    }

    [Fact]
    public void Fognest_archaic_essence_nodes_are_ground_loot_while_quest_flames_beehive_and_cheat_refills_stay_out()
    {
        var essence = Facts.I(ArchaicEssence2, "Material_T2_Fognest_Ressource", "Materials", en: "Archaic Essence II");
        var questItem = Facts.I(9001, "Prop_Component_T2_Crucible", "BuildTools");
        var basePlate = Facts.T("Fognest_BasePlate02a", ["Destructible"]);
        var placeItem = Facts.I(9002, "Prop_Fognest_Ressource_item_02a", "BuildTools", [basePlate.Guid]);

        var fognestA = Facts.T("Fognest_Ressource_Destructible_02_a", FognestComps, yield: [ArchaicEssence2]);
        var fognestB = Facts.T("Fognest_Ressource_Destructible_02_b", FognestComps, yield: [ArchaicEssence2]);
        var fognestC = Facts.T("Fognest_Ressource_Destructible_02_c", FognestComps, yield: [ArchaicEssence2]);
        var cheatRefill = Facts.T("Prop_Chest_Cheat_Refill_a_Wood", CheatRefillComps);
        var waspHive = Facts.T("LootPickup_Food_Sweets_BeeHive_Wasp", WaspHiveComps);
        var shroudFlame = Facts.T("Prop_FlamePower_Restore_Prop_Capsule", ShroudCapsuleComps);
        var questPickup = Facts.T("LootPickup_NPC_Quest_Crucible", Facts.Pickup, yield: [9001]);

        var c = Facts.Run(
            [basePlate, fognestA, fognestB, fognestC, cheatRefill, waspHive, shroudFlame, questPickup],
            [essence, questItem, placeItem]);

        foreach (var n in new[] { fognestA, fognestB, fognestC })
            Assert.Equal(Group.Ground, Facts.Rule(c, n)?.Group);
        Assert.Null(Facts.Rule(c, cheatRefill));
        Assert.Null(Facts.Rule(c, waspHive));          // toggle/destructible hive -> SmashHives, not LootInteractionEvent
        Assert.Equal(SmashKind.Beehive, c.Smash[waspHive.Guid]);
        Assert.Null(Facts.Rule(c, shroudFlame));       // Shroud timer restore: player's choice
        Assert.Null(Facts.Rule(c, questPickup));       // quest/NPC pickup: player's choice
    }

    [Fact]
    public void Player_planted_refill_tree_harvests_from_inventory_skips_when_empty_refills_and_respects_base_and_permissions()
    {
        var treeTpl = Facts.T("Scatter_Loot_DeepWoods_Hazelnut_d_nuts_harvest_Playerplanted_Refill", RefillHazelnutComps);
        var grower = Facts.T("T2_Plant_Growth_Hazelnut_bush", ["Growth", "Upgrade"],
            new() { ["Upgrade.stages"] = treeTpl.Guid.ToString() });
        var c = Facts.Run([treeTpl, grower]);
        var rule = Facts.Rule(c, treeTpl);
        Assert.NotNull(rule);

        // 1. Empty tree -> 0 loots, 0 accepts; refills -> harvested; refills again -> harvested again.
        var table = TemplateTable.FromRules(c.Templates);
        var rig = new LoopRig(s => { s.OpenDelay = 1.0f; s.Plants = true; s.CropsInBase = true; }, templates: table);
        var tree = rig.Game.Add(treeTpl.Guid, 4, LoopRig.OfferInv);
        tree.Offer = new Offer(true, false, 1);
        tree.Slots = [];   // regrowing: empty inventory

        rig.ScanFor(LootLoop.LivestockEveryMs + 200);
        Assert.Empty(rig.Game.Loots);
        Assert.Empty(rig.Game.Interacts);

        // Refilled with nuts -> taken without accept; emptied -> skipped until refilled again.
        tree.Slots = [new ContainerSlot(1, Apple, 3)];
        rig.ScanFor(LootLoop.LivestockEveryMs + 200);
        Assert.Single(rig.Game.Loots);
        Assert.Empty(rig.Game.Interacts);

        tree.Slots = [];
        rig.ScanFor(LootLoop.LivestockEveryMs - 200);
        Assert.Single(rig.Game.Loots);

        tree.Slots = [new ContainerSlot(1, Apple, 2)];
        rig.ScanFor(LootLoop.LivestockEveryMs + 200);
        Assert.Equal(2, rig.Game.Loots.Count);

        // 2. In a base with CropsInBase = false -> left alone (Grown flag).
        var baseRig = new LoopRig(s => { s.Plants = true; s.CropsInBase = false; }, templates: table);
        baseRig.Game.PlayerList[0] = baseRig.Game.PlayerList[0] with { NearBase = true };
        var baseTree = baseRig.Game.Add(treeTpl.Guid, 4, LoopRig.OfferInv);
        baseTree.Slots = [new ContainerSlot(1, Apple, 3)];
        baseRig.ScanFor(LootLoop.LivestockEveryMs + 200);
        Assert.Empty(baseRig.Game.Loots);

        // 3. Visitor without CanAccessInventories permission (InteractionLock) -> left alone.
        var permRig = new LoopRig(s => { s.Plants = true; s.CropsInBase = true; }, templates: table);
        permRig.Game.PlayerList[0] = permRig.Game.PlayerList[0] with { MayOpenInventories = false };
        var permTree = permRig.Game.Add(treeTpl.Guid, 4, LoopRig.OfferInv);
        permTree.Slots = [new ContainerSlot(1, Apple, 3)];
        permRig.ScanFor(LootLoop.LivestockEveryMs + 200);
        Assert.Empty(permRig.Game.Loots);
        Assert.Empty(permRig.Game.Moves);

        // 4. Skip list keeps skipped items and moves the rest.
        var skipRig = new LoopRig(s => { s.Plants = true; s.SkipList = "=Flint"; }, templates: table);
        var skipTree = skipRig.Game.Add(treeTpl.Guid, 4, LoopRig.OfferInv);
        skipTree.Slots = [new ContainerSlot(1, Apple, 2), new ContainerSlot(2, Flint, 1)];
        skipRig.ScanAfter(100);
        Assert.Empty(skipRig.Game.Loots);
        var move = Assert.Single(skipRig.Game.Moves);
        Assert.Equal((skipTree.Id, 1UL), (move.From, move.Slot));
    }
}
