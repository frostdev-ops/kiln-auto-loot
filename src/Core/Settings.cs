// SPDX-License-Identifier: MIT
// The settings, split by who owns them.
//   PersonalSettings: one player's choices (the player's own game, kiln-auto-loot-client.json). In a hosted game the
//     host's F8 window edits them; on a dedicated server each player's game sends its own to the server.
//   ServerSettings: what the world does for everyone (kiln-auto-loot-server.json): the mod on or off, stack size,
//     the backpack cheat, the limits a server puts on personal choices, and the personal defaults for players who
//     join without the mod.
// Property names are the settings keys (camelCase in the JSON files and on the wire). Everything applies at once
// except `enabled`, which waits for the world to start again.
using Kiln;

namespace KilnAutoLoot.Core;

/// <summary>One player's settings. Property names are the settings keys.</summary>
public sealed class PersonalSettings
{
    // Looting
    [Comment("Pick things up by walking past them (F9). false = only what you take yourself with E, and nothing is smashed.")] public bool Looting { get; set; } = true;
    [Comment("Loot corpses only: empty defeated enemies and take what they drop (bosses as bosses says, elites as elites says); nothing else is picked up, harvested, opened, smashed or cut down. The other switches keep their values and count again when this is false.")]
    public bool CorpsesOnly { get; set; }
    [Comment("How far around you the mod reaches, in meters (also how far smashing reaches)."), Range(1, 50)] public float Radius { get; set; } = 15f;
    [Comment("Take things where they lie. false = the game's short pull range; mushrooms and other fixed pickups need to be within reach.")] public bool TakeInPlace { get; set; } = true;
    [Comment("Only take what is in plain view from where you stand. Where the game or server can check line of sight, this decides what is in reach; elsewhere heightAbove and heightBelow do.")] public bool VisibleOnly { get; set; } = true;
    [Comment("Loose things in the open world: rocks, sticks, ore, mushrooms, dropped potions and arrows. Off: boulders are not smashed either.")] public bool GroundLoot { get; set; } = true;
    [Comment("Stones and stone piles. Also decides whether boulders and stone carts get smashed. Needs groundLoot (off: no stones, no boulders).")] public bool Stones { get; set; } = true;
    [Comment("Old books lying in villages and ruins (they give Old Books). Off by default; never in or near a base. Needs groundLoot.")] public bool OldBooks { get; set; } = false;
    [Comment("Fossils, urns, gnomes and the other finds you collect for their own sake.")] public bool Collectibles { get; set; } = true;
    [Comment("What grows on living plants: berries, herbs, fibre, reeds.")] public bool Plants { get; set; } = true;
    [Comment("Critters you catch as fishing bait: fireflies, moths, grasshoppers, scarabs, pillbugs, frogs, maggots. Never animals or pets.")] public bool Critters { get; set; } = true;
    [Comment("Ripe crops from farm beds out in the world, away from any base. Seedlings are left alone.")] public bool Crops { get; set; } = true;
    [Comment("Ripe crops while you are in or near a base (fields there may be decoration), and there also the plants you can grow yourself (algae, wheat, pumpkins, bushes). Seedlings are left alone.")] public bool CropsInBase { get; set; } = true;
    [Comment("Fish swimming free within the main radius, as you grab them by hand while swimming (mostly in the Veilwater Basin's lakes). Fishing spots give fish only to a rod; fish you release into a pond stay. Off by default.")] public bool Fish { get; set; }
    [Comment("What your grown farm animals have ready (milk, wool, ...), within the main radius. Babies and pets are never touched. On a server, only for players whose user group may access inventories. Off by default.")] public bool AnimalProduce { get; set; }
    [Comment("Items the mod leaves where they are, comma separated. =Name = that one item, #Group = a whole group, a plain word = every item whose name contains it.")]
    public string SkipList { get; set; } = "";
    [Comment("Inside a player's Flame Altar build zone: still auto-loot items on the skip list (Only mode and gather focus still decide as usual).")]
    public bool LootSkippedInBase { get; set; } = false;
    [Comment("Show a short note when an item on the skip list stays behind.")] public bool SkipNotice { get; set; } = true;

    // Which list decides, and gear rarity
    [Comment("Which list decides: skip = take everything except the skip list, only = take nothing except the only list.")]
    public FilterMode ItemFilter { get; set; } = FilterMode.Skip;
    [Comment("With itemFilter only: the items to take, the same kind of entries as the skip list.")]
    public string OnlyList { get; set; } = "";
    [Comment("Weapons, armor, rings and shields below this rarity stay where they are: common, uncommon, rare, epic or legendary.")]
    public GearRarity MinGearRarity { get; set; } = GearRarity.Common;

    // Where: a height window around you, the fallback where line of sight cannot decide (0.2.8; it was the only check
    // before Kiln had line of sight)
    [Comment("Where line of sight cannot be checked (or visibleOnly is off): only take what is at most this many meters above you (critters: the main radius instead). 0 = no limit."), Range(0, 50)] public float HeightAbove { get; set; }
    [Comment("Where line of sight cannot be checked (or visibleOnly is off): only take what is at most this many meters below you (critters: the main radius instead). 0 = no limit."), Range(0, 50)] public float HeightBelow { get; set; }

    // The bag
    [Comment("Only top up stacks you already carry, up to full; never start a new stack.")] public bool FillCarriedStacks { get; set; }
    [Comment("Keep this many bag slots free: once only these are left, only stacks you carry are topped up. 0 = off."), Range(0, 64)]
    public int KeepFreeSlots { get; set; }
    [Comment("Stop taking an item once you carry this many, comma separated: =Name:500 for one item, #Group:2000 for a group.")]
    public string CarryLimits { get; set; } = "";

    // Ranges per group: 0 = use radius; a group may reach further than radius
    [Range(0, 50)] public float GroundRadius { get; set; }
    [Range(0, 50)] public float CollectiblesRadius { get; set; }
    [Range(0, 50)] public float PlantsRadius { get; set; }
    [Range(0, 50)] public float CropsRadius { get; set; }
    [Range(0, 50)] public float CorpsesRadius { get; set; }
    [Range(0, 50)] public float ChestsRadius { get; set; }

    // Enemies
    [Comment("Hold off while an enemy is within enemyDistance meters; carry on 2 seconds after the last one is gone.")] public bool EnemyPause { get; set; }
    [Range(1, 50)] public float EnemyDistance { get; set; } = 10f;

    // Containers
    [Comment("Empty the bodies of defeated enemies, and take what they drop.")] public bool Corpses { get; set; } = true;
    [Comment("Bosses and mini bosses count as corpses too. false = you loot those yourself. Elites have their own switch (elites).")] public bool Bosses { get; set; } = true;
    [Comment("Elite enemies count as corpses too. false = you loot those yourself. A boss or mini boss that is also an elite follows bosses. Settings written before 0.2.26 start this from bosses.")]
    public bool Elites { get; set; } = true;
    [Comment("Seconds to wait before a newly found corpse, chest or plant is opened, so the game can fill it (0-5)."), Range(0, 5)] public float OpenDelay { get; set; } = 1f;
    [Comment("Empty chests, coffins, cupboards and heaps out in the world. Chests you built are never touched.")] public bool Chests { get; set; } = true;
    [Comment("Leave quest items in containers so you take them yourself.")] public bool LeaveQuestItems { get; set; } = true;

    // Smashing
    [Comment("Break barrels, crates, pots and wrecked furniture around you, up to four a second, nearest first. Never in a base.")] public bool Smash { get; set; } = true;
    [Comment("Only where the server's Kiln cannot tell who placed a prop: also break furniture that players could build, well away from any base. Elsewhere furniture the world placed breaks like any barrel and furniture a player built never does.")] public bool SmashBuildables { get; set; } = true;
    [Comment("Experimental: bring down trees, stumps and logs around you. They may not grow back.")] public bool FellTrees { get; set; }
    [Comment("With fellTrees: a tree that would give something your skip list leaves (with itemFilter only or the gather focus: something they do not take). leaveStanding = it stays standing. cutDown = it comes down, and what you skip stays on the ground: while this is chosen, nothing you skip flies to you when you walk over it (from trees or anything else); press E to take it. A tree that gives nothing you take stays standing either way.")]
    public SkippedTrees TreesWithSkipped { get; set; } = SkippedTrees.LeaveStanding;
    [Comment("Break wild bee hives around you (some let wasps out).")] public bool SmashHives { get; set; }
    [Comment("Your bombs and explosive arrows give you what they blow out of the ground, as your pickaxe does: stone, dirt, ore and the other ground materials, in the game's own amounts. A full bag leaves the rest on the ground. Digging stays unchanged. Overlapping digs or ground that cannot be checked give no extra materials. Off by default.")]
    public bool BlastMining { get; set; }

    // Salvage (gear into runes, the game's own Trash yield)
    [Comment("Rules for gear you pick up from the world from now on, comma separated: kind:rarity[:level], kind = all, weapons, shields, armor or rings, rarity = the highest that counts, level = the highest (0 or none = any); a ! at the end switches a rule off. Empty = no rules. Never touches what you already carry, chests, or worn gear.")]
    public string SalvageRules { get; set; } = "";
    [Comment("Not used in this version: every rule only marks new gear, and you salvage marked gear yourself from the Salvage tab. Salvaging at once comes back once Kiln can prove an item's history.")]
    public SalvageAction SalvageRuleAction { get; set; } = SalvageAction.Mark;
    [Comment("Ask before salvaging marked gear, with the count, the runes and the list.")] public bool SalvageConfirm { get; set; } = true;

    // The window
    [Comment("Language of the window and the notes: auto, en or de.")] public string Language { get; set; } = "auto";

    // Bookkeeping
    [Comment("Which defaults these settings started from (Kiln Auto Loot keeps it up to date; leave it as it is).")]
    public int SettingsVersion { get; set; } = SettingsMigration.CurrentVersion;

    public PersonalSettings Clone() => (PersonalSettings)MemberwiseClone();
}

/// <summary>What the server decides for everyone.</summary>
public sealed class ServerSettings
{
    // read once when a world starts (LootServer keeps that value for the world), not marked RequiresRestart: Kiln would keep
    // the old value until the mod loads again, and the mod stays loaded from one hosted world to the next
    [Comment("Kiln Auto Loot on or off for this world. Takes effect when the world starts again.")] public bool Enabled { get; set; } = true;
    [Comment("Largest stack of a stackable item, up to 65535. 0 = the game's own sizes. If the mod is removed or this is lowered, the game cuts bigger stacks down when it loads them."), Range(0, 65535)]
    public int MaxStack { get; set; } = 9999;
    [Comment("Cheat: crafting any backpack gives the top one, each ingredient costing just one.")] public bool BackpackCheat { get; set; }
    [Comment("Write the mod's counters to its log every 5 seconds.")] public bool CounterLog { get; set; }

    [Comment("Caps on what players may choose for themselves.")] public ServerLimits Limits { get; set; } = new();
    [Comment("Settings used for players whose game does not have Kiln Auto Loot.")] public PersonalSettings Defaults { get; set; } = new();
}

/// <summary>Caps the server puts on personal settings (the server clamps what a player sends).</summary>
public sealed class ServerLimits
{
    [Comment("The furthest any player's radius may reach, in meters."), Range(1, 50)] public float MaxRadius { get; set; } = 50f;
    [Comment("false = no smashing for anyone.")] public bool AllowSmash { get; set; } = true;
    [Comment("false = no tree felling for anyone.")] public bool AllowFelling { get; set; } = true;
    [Comment("false = no bee hive smashing for anyone.")] public bool AllowHives { get; set; } = true;
    [Comment("false = bombs and explosive arrows give nobody materials (blastMining off for everyone).")] public bool AllowBlastMining { get; set; } = true;
    [Comment("false = no salvaging through the mod for anyone (the game's own Trash still works).")] public bool AllowSalvage { get; set; } = true;
}

/// <summary>What a salvage rule does with new gear.</summary>
public enum SalvageAction { Mark, Salvage }

/// <summary>Which list decides what is taken.</summary>
public enum FilterMode { Skip, Only }

/// <summary>What "Cut down trees" does with a tree that would give something the item filter leaves (0.2.25):
/// LeaveStanding is 0.2.24's rule; CutDown brings it down and keeps what the filter leaves on the ground
/// (Server/PickupHold).</summary>
public enum SkippedTrees { LeaveStanding, CutDown }

/// <summary>The game's item rarities, lowest first.</summary>
public enum GearRarity { Common, Uncommon, Rare, Epic, Legendary }
