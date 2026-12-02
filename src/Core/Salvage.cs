// SPDX-License-Identifier: MIT
// Salvage's pure rules. Salvaging gear into runes is the game's own item menu Trash (ItemActionType 2): the server's
// handler destroys the slot and adds the yield in one transaction. Its yield, as that handler computes it (server
// 26430253, functions 0x93bab0 and the upgrade cost 0x93fa30), is SalvageFormula. The rest: the rules for new
// pickups (SalvageRules), what is never salvaged (SalvageCheck), the ledger that keeps a salvage whole across a save
// (SalvageLedger), which pieces of new gear are world loot for the rules (SalvageHandTakes, SalvageSettle) and where
// each came from (SalvageOrigin: only gear picked up loose from the ground may be salvaged by a rule). No Kiln calls.
using System.Text.Json.Serialization;
using Kiln;

namespace KilnAutoLoot.Core;

/// <summary>The upgrade-cost factor an item gets by its EquipmentSlotType (the game's switch: weapons, tools and
/// shields; armour Head to Feet; rings; everything else 1).</summary>
public enum SlotGroup { Other, WeaponOrShield, Armor, Ring }

/// <summary>What a rule names: All = any gear (also tools and other gear with upgrades).</summary>
public enum SalvageKind { All, Weapons, Shields, Armor, Rings }

/// <summary>The fields of the game's keen::BalancingTable the yield reads. RuneItem: perkCostItem's GUID (Runes).</summary>
public sealed record SalvageBalancing(uint Seed, float Creep, uint TrashStart, uint TrashEnd, float WeaponsShield,
    float Armor, float Rings, Guid RuneItem);

/// <summary>The world's settings the yield reads: perkCostFactor and perkUpgradeRecyclingFactor.</summary>
public readonly record struct SalvageFactors(float PerkCostFactor, float RecyclingFactor)
{
    public static readonly SalvageFactors GameDefaults = new(1f, 0.5f);
}

public static class SalvageFormula
{
    /// <summary>The game's rounding: half away from zero, then truncated.</summary>
    public static int Round(float v) => v >= 0f ? (int)(v + 0.5f) : (int)(v - 0.5f);

    /// <summary>The factor group of an EquipmentSlotType, by its name (the game's switch maps 1-7 and Shield to the
    /// weapons factor, Armour_Head..Armour_Feet to armour, Armour_Ring to rings).</summary>
    public static SlotGroup GroupOf(string? slotType) => slotType switch
    {
        "MeleeWeapon" or "Tool" or "BuildTool" or "MidRangeWeapon" or "RangeWeapon" or "Arrow" or "Spell" or "Shield" => SlotGroup.WeaponOrShield,
        "Armour_Head" or "Armour_UpperBody" or "Armour_Arms" or "Armour_LowerBody" or "Armour_Feet" => SlotGroup.Armor,
        "Armour_Ring" => SlotGroup.Ring,
        _ => SlotGroup.Other,
    };

    /// <summary>The kind a rule names for an EquipmentSlotType; All for gear that is none of the four.</summary>
    public static SalvageKind KindOf(string? slotType) => slotType switch
    {
        "MeleeWeapon" or "MidRangeWeapon" or "RangeWeapon" or "Spell" => SalvageKind.Weapons,
        "Shield" => SalvageKind.Shields,
        "Armour_Head" or "Armour_UpperBody" or "Armour_Arms" or "Armour_LowerBody" or "Armour_Feet" => SalvageKind.Armor,
        "Armour_Ring" => SalvageKind.Rings,
        _ => SalvageKind.All,
    };

    private static float FactorOf(SlotGroup g, SalvageBalancing b) => g switch
    {
        SlotGroup.WeaponOrShield => b.WeaponsShield,
        SlotGroup.Armor => b.Armor,
        SlotGroup.Ring => b.Rings,
        _ => 1f,
    };

    /// <summary>The upgrade cost at level n (0x93fa30): (seed x creep x n + seed) x perkCostFactor x the slot factor.
    /// Float steps in the game's order.</summary>
    public static int Cost(int n, SlotGroup g, SalvageBalancing b, SalvageFactors f)
    {
        var scale = f.PerkCostFactor;
        if (g != SlotGroup.Other) scale *= FactorOf(g, b);
        var seed = (float)b.Seed;
        var x = seed * b.Creep;
        x *= n;
        x += seed;
        x *= scale;
        return Round(x);
    }

    /// <summary>The runes the game's Trash gives for gear of level L with A upgrades in all (availablePerks) and U of them
    /// unlocked (0x93bab0): A x cost(max(L - U, 1)), plus round(recycling x U x round(cost(L) x pct(L))) with
    /// pct(L) = trashStart + (trashEnd - trashStart) / 100 x L.</summary>
    public static int Yield(int level, int available, int unlocked, SlotGroup g, SalvageBalancing b, SalvageFactors f)
    {
        var baseRunes = Cost(Math.Max(level - unlocked, 1), g, b, f) * available;
        var sum = 0;
        if (unlocked > 0)
        {
            var span = (float)unchecked(b.TrashEnd - b.TrashStart);
            var pct = span / 100f * level + b.TrashStart;
            var each = Round(Cost(level, g, b, f) * pct);
            for (var i = 0; i < unlocked; i++) sum += each;
        }
        return Round(sum * f.RecyclingFactor) + baseRunes;
    }
}

/// <summary>One rule for new pickups: gear of this kind up to this rarity (and level; 0 = any) is marked or salvaged.</summary>
public sealed record SalvageRule(SalvageKind Kind, GearRarity UpTo, int MaxLevel, bool On);

public static class SalvageRules
{
    public const int MaxRules = 6;
    /// <summary>The highest level gear reaches: 55 and its upgrades.</summary>
    public const int MaxLevelCap = 60;

    private static readonly Dictionary<string, SalvageKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["all"] = SalvageKind.All, ["weapons"] = SalvageKind.Weapons, ["shields"] = SalvageKind.Shields,
        ["armor"] = SalvageKind.Armor, ["armour"] = SalvageKind.Armor, ["rings"] = SalvageKind.Rings,
    };

    /// <summary>"kind:rarity[:level][!]" entries, comma separated; "!" = the rule is off. Entries that do not read are
    /// left out; at most <see cref="MaxRules"/>.</summary>
    public static IReadOnlyList<SalvageRule> Parse(string? text)
    {
        var list = new List<SalvageRule>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (var raw in text.Split(','))
        {
            if (list.Count >= MaxRules) break;
            var e = raw.Trim();
            var on = true;
            if (e.EndsWith('!'))
            {
                on = false;
                e = e[..^1].TrimEnd();
            }
            var parts = e.Split(':');
            if (parts.Length is < 2 or > 3) continue;
            if (!Kinds.TryGetValue(parts[0].Trim(), out var kind)) continue;
            if (!Enum.TryParse<GearRarity>(parts[1].Trim(), true, out var rarity) || !Enum.IsDefined(rarity)) continue;
            var level = 0;
            if (parts.Length == 3 && !int.TryParse(parts[2].Trim(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out level)) continue;
            list.Add(new SalvageRule(kind, rarity, Math.Clamp(level, 0, MaxLevelCap), on));
        }
        return list;
    }

    public static string Format(IEnumerable<SalvageRule> rules) => string.Join(", ", rules.Take(MaxRules).Select(r =>
        $"{r.Kind.ToString().ToLowerInvariant()}:{r.UpTo.ToString().ToLowerInvariant()}" +
        (r.MaxLevel > 0 ? ":" + r.MaxLevel.ToString(System.Globalization.CultureInfo.InvariantCulture) : "") + (r.On ? "" : "!")));

    /// <summary>The rule takes gear of <paramref name="kind"/> (All matches every kind; a kind rule only its own) with a
    /// known rarity up to UpTo and a level up to MaxLevel (0 = any).</summary>
    public static bool Matches(SalvageRule r, SalvageKind kind, int rarity, int level)
    {
        if (!r.On || rarity < 0 || rarity > (int)GearRarity.Legendary) return false;
        if (r.Kind != SalvageKind.All && r.Kind != kind) return false;
        if (rarity > (int)r.UpTo) return false;
        return r.MaxLevel <= 0 || level <= r.MaxLevel;
    }

    public static SalvageRule? FirstMatch(IReadOnlyList<SalvageRule> rules, SalvageKind kind, int rarity, int level) =>
        rules.FirstOrDefault(r => Matches(r, kind, rarity, level));
}

/// <summary>Where an item is: the player's own backpack (the generic slots), a Salvage chest, anywhere else.</summary>
public enum SalvagePlace { Backpack, SalvageChest, Elsewhere }

/// <summary>Why an item may not be salvaged; None = it may. Salvaging: its take is out right now (the in-flight window,
/// until Kiln answers the take), so marks and Keep wait for the answer. Only ever added to (a game from before shows a
/// new one's key).</summary>
public enum SalvageBlock : byte { None, Equipped, Kept, Quest, Gem, NoPerks, Elsewhere, NoYield, Changed, NoRoom, NoAccount, Stopped, Salvaging }

/// <summary>Whose runes a ledger entry owes: the player's Steam id when the game logged one, else their account id
/// (top bit set, so it never equals a Steam id), else the hosting game's own player (Host): a host is no network peer,
/// so the game logs no Steam id for them. 0 = nobody can be named again: such a player's gear is not salvaged.</summary>
public static class SalvageOwner
{
    public const ulong Host = 1;

    public static ulong Of(ulong steamId, ulong accountId, bool isHost)
    {
        if (steamId != 0) return steamId;
        if (accountId != 0) return accountId | (1UL << 63);
        return isHost ? Host : 0;
    }
}

/// <summary>What the check needs to know about one item. GemInSocket null: the socket could not be read.</summary>
public readonly record struct SalvageFacts(SalvagePlace Place, bool Equipped, bool Kept, bool Quest, bool HasPerks,
    bool HasSocket, bool? GemInSocket, int Runes);

public static class SalvageCheck
{
    /// <summary>The first reason that applies, in this order: worn, kept, quest, a gem (or a socket that cannot be
    /// read), no upgrade data (the game's Trash salvages only gear with it), not in the backpack or a Salvage chest,
    /// no runes.</summary>
    public static SalvageBlock Of(in SalvageFacts f)
    {
        if (f.Equipped) return SalvageBlock.Equipped;
        if (f.Kept) return SalvageBlock.Kept;
        if (f.Quest) return SalvageBlock.Quest;
        if (f.HasSocket && f.GemInSocket != false) return SalvageBlock.Gem;
        if (!f.HasPerks) return SalvageBlock.NoPerks;
        if (f.Place == SalvagePlace.Elsewhere) return SalvageBlock.Elsewhere;
        if (f.Runes <= 0) return SalvageBlock.NoYield;
        return SalvageBlock.None;
    }

    /// <summary>A chest is a Salvage chest when the name a player gave it (Rename) is the salvageChestName setting,
    /// ignoring case and outer spaces. An empty setting makes none.</summary>
    public static bool IsSalvageChest(string? chestName, string? setting)
    {
        var want = setting?.Trim() ?? "";
        if (want.Length == 0 || chestName is null) return false;
        return string.Equals(chestName.Trim(), want, StringComparison.OrdinalIgnoreCase);
    }
}

public enum LedgerState { Taking, Owed }

/// <summary>One salvage in flight. Ticket: also written on the item's own data before the take, so a load can tell
/// whether the take made it into the save.</summary>
public sealed class LedgerEntry
{
    public string Ticket { get; set; } = "";
    public ulong SteamId { get; set; }
    public string Item { get; set; } = "";
    public uint RuneItem { get; set; }
    public int Runes { get; set; }
    public LedgerState State { get; set; }
    public long CreatedMs { get; set; }
}

/// <summary>The salvages between "the item goes" and "the runes are in", saved with the world (WorldData): Taking
/// before the take, Owed after it, gone once the runes are given. Item loss and duplicates need a save inside that
/// window; the ledger settles both after a load (ResolveAfterLoad, then the owed runes are paid).</summary>
public sealed class SalvageLedger
{
    [JsonInclude] public List<LedgerEntry> Entries { get; private set; } = [];

    public LedgerEntry? Find(string ticket) => Entries.FirstOrDefault(e => e.Ticket == ticket);

    public string Begin(ulong steamId, string item, uint runeItem, int runes, long nowMs)
    {
        string ticket;
        do ticket = Guid.NewGuid().ToString("N")[..16];
        while (Find(ticket) is not null);
        Entries.Add(new LedgerEntry { Ticket = ticket, SteamId = steamId, Item = item, RuneItem = runeItem, Runes = runes,
            State = LedgerState.Taking, CreatedMs = nowMs });
        return ticket;
    }

    public void Taken(string ticket)
    {
        if (Find(ticket) is { } e) e.State = LedgerState.Owed;
    }

    public void TakeFailed(string ticket) => Entries.RemoveAll(e => e.Ticket == ticket && e.State == LedgerState.Taking);

    public void Paid(string ticket) => Entries.RemoveAll(e => e.Ticket == ticket);

    public IEnumerable<LedgerEntry> OwedTo(ulong steamId) =>
        Entries.Where(e => e.State == LedgerState.Owed && e.SteamId == steamId);

    /// <summary>After the world loaded: a Taking entry whose ticket is still on an item did not make the save before
    /// its take (dropped: the item is there); one whose ticket is on no item lost its item (now Owed).</summary>
    public (int Dropped, int NowOwed) ResolveAfterLoad(Func<string, bool> ticketOnAnItem)
    {
        int dropped = 0, owed = 0;
        foreach (var e in Entries.Where(e => e.State == LedgerState.Taking).ToList())
        {
            if (ticketOnAnItem(e.Ticket))
            {
                Entries.Remove(e);
                dropped++;
            }
            else
            {
                e.State = LedgerState.Owed;
                owed++;
            }
        }
        return (dropped, owed);
    }
}

/// <summary>Where a piece of new gear came from, as far as the server can prove it. Only <see cref="Ground"/> may be
/// salvaged by a rule. Gear out of a chest or a corpse (<see cref="Container"/>, the default) is only ever marked: a
/// player may have put it in there, and nothing that survives every case (a restart, a joining player's gear, another
/// player's hands) proves otherwise, while salvage destroys items.</summary>
public enum SalvageOrigin
{
    /// <summary>Out of world loot's inventory (a chest or corpse), by Auto Loot or by hand: a rule marks it at most.</summary>
    Container,
    /// <summary>Picked up loose from the ground: Kiln's items-received event says the game made this very item at the
    /// pickup (Kind World, its own pickup). A loose item never carries an item of a player's (Enshrouded has no drop to
    /// the ground; a player's death drop is a grave, an inventory), so a rule could salvage it with automatic salvage on
    /// (<see cref="AutoSalvage"/>, off in 0.2.21: every rule marks).</summary>
    Ground,
}

/// <summary>The switch for automatic salvage: a salvage rule that destroys gear by itself, without the player's own
/// action. OFF in 0.2.21 (owner: "Mark only, Kiln fixes next"), and not a setting: every rule only marks, ground loot
/// included, and gear is destroyed only by a salvage the player starts. The ground loot machinery behind it (SalvageIntake's
/// ground eligibility, ModSpawns, the rule's request in SalvageJobs, Kiln's checked take for it) stays and is tested, and
/// is switched on in a later release, after review, once Kiln has (a) a take that checks at transaction time that the
/// item is unchanged since it was ruled (Kiln's checked take reads slot, stamp and gem slot, not the item's history: an
/// item that went A to B to A after the rule's last check still goes) and (b) an authoritative origin for the loose item of
/// every spawn path (a loader outside Kiln, or Kiln's EMF adapter, spawns without Kiln's list).</summary>
public static class AutoSalvage
{
    public static bool On => false;
}

/// <summary>Who made the loose item a ground pickup came from (its source entity). Only Kiln can say Game: nothing else
/// proves a loose item is no mod's, so a source nothing names is Unknown, and Unknown is marked at most (fail closed).</summary>
public enum LooseSource
{
    /// <summary>Nothing names its maker (every pickup until Kiln's event says who made the loose item): a rule marks the
    /// pickup at most.</summary>
    Unknown,
    /// <summary>Kiln says the game made it (a loot drop, a plant). With automatic salvage on, a rule may salvage the
    /// pickup.</summary>
    Game,
    /// <summary>One a mod spawned (Kiln says so, or it is in <see cref="ModSpawns"/>): it may hold gear a mod took from a
    /// player and made loose again, so a rule marks the pickup at most.</summary>
    Mod,
}

/// <summary>The entities mods spawned through Kiln in this world (Kiln's EntitySpawnedEvent, posted for every Kiln spawn of
/// any mod, and Kiln's list of what it spawned, which outlives a restart). A ground pickup names the loose item it came
/// from, usually gone by then: one of these is no proof of loot. An entity is forgotten only once it was gone for
/// <see cref="KeepGoneMs"/> (the pickup's event comes a step after the pickup), so an id the game hands out again
/// meanwhile is a mod's for that time. Only ever proof that a mod made one, never that the game did: spawns outside
/// Kiln's managed spawns (another loader, Kiln's EMF adapter with NO_TRACK) are not here, nor is anything when Kiln's
/// native spawn table is absent (Spawn.Tracked is then empty).</summary>
public sealed class ModSpawns(IClock clock)
{
    public const long KeepGoneMs = 60_000;

    private readonly Dictionary<EntityId, long> _spawned = new();   // entity, and since when it is gone (0: not seen gone)
    private readonly List<EntityId> _sweep = [];
    private int _sweepAt;

    public int Count => _spawned.Count;

    /// <summary>A mod spawned this entity through Kiln (or Kiln lists it as one of its spawns).</summary>
    public void Add(EntityId entity)
    {
        if (!entity.IsNone) _spawned[entity] = 0;
    }

    /// <summary>A mod spawned <paramref name="source"/> through Kiln, as far as this world followed it.</summary>
    public bool Knows(EntityId source) => !source.IsNone && _spawned.ContainsKey(source);

    /// <summary>Checks up to <paramref name="budget"/> spawned entities, in turn: one Kiln says is gone (<paramref name="exists"/>
    /// false) is forgotten once it was gone for <see cref="KeepGoneMs"/>; true or null (unknown) keeps it.</summary>
    public void Sweep(Func<EntityId, bool?> exists, int budget)
    {
        var now = clock.NowMs;
        for (var n = 0; n < budget && _spawned.Count > 0; n++)
        {
            if (_sweepAt >= _sweep.Count)
            {
                _sweep.Clear();
                _sweep.AddRange(_spawned.Keys);
                _sweepAt = 0;
            }
            var e = _sweep[_sweepAt++];
            if (!_spawned.TryGetValue(e, out var goneSince)) continue;
            if (exists(e) != false) _spawned[e] = 0;
            else if (goneSince == 0) _spawned[e] = Math.Max(now, 1);
            else if (now - goneSince >= KeepGoneMs) _spawned.Remove(e);
        }
    }
}

/// <summary>One particular item: its item entity and the stamp kiln.items gave it (ItemInstanceRef.Entity.Serial; 0 when
/// item instances are off). The game hands a freed item entity id to the next new item; the stamp tells the two apart.
/// Salvage destroys items, so the rules only ever take an item by both.</summary>
public readonly record struct ItemKey(EntityId Entity, ulong Stamp);

/// <summary>World loot's gear, followed by identity into the player's inventories. When a player opens world loot (a
/// chest's screen, where a drag or Take all brings no pickup note) or loots it (their own E, Auto Loot's loot-all: the
/// game's pickup note names no item entity), the server notes the gear in it, each piece as one particular item
/// (<see cref="ItemKey"/>: entity and stamp, which stay the same through every move), and while the watch lasts finds
/// those very items among what the player carries. Nothing else counts: a piece that left the player meanwhile, a copy
/// another mod made of it, or an item that got its id. Items the player has carried are never one (their own gear put
/// into the chest and taken back).</summary>
public sealed class SalvageHandTakes(IClock clock)
{
    public const long WindowMs = 120_000;

    private sealed class Watch
    {
        public readonly Dictionary<ItemKey, string> Gear = new();   // each with how it came (by hand, loot)
        public long UntilMs;
    }

    private readonly Dictionary<EntityId, Watch> _watch = new();
    private readonly Dictionary<EntityId, HashSet<ItemKey>> _carried = new();

    public bool Watching(EntityId player) =>
        _watch.TryGetValue(player, out var w) && clock.NowMs <= w.UntilMs && w.Gear.Count > 0;

    public void Opened(EntityId player, EntityId chest, IEnumerable<ItemKey> chestGear, string how = "by hand")
    {
        if (!_watch.TryGetValue(player, out var w)) _watch[player] = w = new Watch();
        var carried = _carried.GetValueOrDefault(player);
        foreach (var k in chestGear)
            if (!k.Entity.IsNone && carried?.Contains(k) != true) w.Gear.TryAdd(k, how);
        w.UntilMs = clock.NowMs + WindowMs;
    }

    /// <summary>Gear the player carries now (all of it, or one piece Kiln's items-received event named): the watched
    /// items that arrived (each once, with how it came); every item is noted as carried. A piece another player's watch
    /// follows changed hands: that watch lets it go (what comes back of it is no world loot for them).</summary>
    public IReadOnlyList<(ItemKey Item, string How)> Backpack(EntityId player, IEnumerable<ItemKey> carriedGear)
    {
        if (!_carried.TryGetValue(player, out var carried)) _carried[player] = carried = [];
        var arrived = new List<(ItemKey, string)>();
        var live = _watch.TryGetValue(player, out var w) && clock.NowMs <= w.UntilMs;
        if (w is not null && !live) _watch.Remove(player);
        foreach (var k in carriedGear)
        {
            if (live && w!.Gear.Remove(k, out var how)) arrived.Add((k, how));
            carried.Add(k);
            foreach (var (other, ow) in _watch)
                if (other != player) ow.Gear.Remove(k);
        }
        return arrived;
    }

    /// <summary>These items are someone's (seen carried before): no watch follows them any more.</summary>
    public void Drop(IEnumerable<ItemKey> items)
    {
        foreach (var k in items)
            foreach (var w in _watch.Values) w.Gear.Remove(k);
    }

    public void Forget(EntityId player)
    {
        _watch.Remove(player);
        _carried.Remove(player);
    }
}

/// <summary>New gear from the world waits a moment before the rules look at it, because another mod may still change
/// it: Loot Leveler, for one, raises looted gear to the player's level right after it lands. When the very item that
/// arrived (its entity and stamp) is still carried after <see cref="SettleMs"/>, the rules take it as it is then. When it
/// is gone (another mod swapped it for a copy, the player moved it away or threw it away) the rules take nothing: a copy
/// cannot be told apart from the player's own gear for sure, and salvage destroys items. Each arrival waits on its own.</summary>
public sealed class SalvageSettle(IClock clock)
{
    public const long SettleMs = 1500;

    /// <summary>A settled arrival: the item, how it arrived and where it came from. <see cref="Left"/>: it was no longer
    /// carried (the rules leave it).</summary>
    public readonly record struct Due(EntityId Player, ItemKey Item, string How, bool Left, SalvageOrigin Origin);

    private sealed class Fresh(ItemKey item, string how, long dueMs, SalvageOrigin origin)
    {
        public ItemKey Item { get; } = item;
        public string How { get; } = how;
        public long DueMs { get; } = dueMs;
        public SalvageOrigin Origin { get; set; } = origin;
    }

    private readonly Dictionary<EntityId, List<Fresh>> _fresh = new();

    public bool Pending(EntityId player) => _fresh.TryGetValue(player, out var l) && l.Count > 0;

    /// <summary>This item arrived and waits to settle.</summary>
    public bool Waiting(EntityId player, ItemKey item) => _fresh.TryGetValue(player, out var l) && l.Any(f => f.Item == item);

    public IEnumerable<EntityId> Players => _fresh.Where(p => p.Value.Count > 0).Select(p => p.Key).ToList();

    /// <summary>World gear arrived: this very item, from <paramref name="origin"/>. One that waits already is not added
    /// again; when one way says it came out of a chest or corpse, that is where it came from (salvage destroys items).</summary>
    public void Arrived(EntityId player, ItemKey item, string how, SalvageOrigin origin)
    {
        if (!player.IsPlayer || item.Entity.IsNone) return;
        if (!_fresh.TryGetValue(player, out var list)) _fresh[player] = list = [];
        if (list.FirstOrDefault(f => f.Item == item) is { } waiting)
        {
            if (origin == SalvageOrigin.Container) waiting.Origin = SalvageOrigin.Container;
            return;
        }
        list.Add(new Fresh(item, how, clock.NowMs + SettleMs, origin));
    }

    /// <summary>The settled arrivals of one player. <paramref name="carriedNow"/>: every gear item the player carries now
    /// (backpack, action bar, worn and held), each by entity and stamp.</summary>
    public IReadOnlyList<Due> Poll(EntityId player, IReadOnlyCollection<ItemKey> carriedNow)
    {
        if (!_fresh.TryGetValue(player, out var list) || list.Count == 0) return [];
        var now = clock.NowMs;
        var due = new List<Due>();
        foreach (var f in list.ToList())
        {
            if (now < f.DueMs) continue;
            due.Add(new Due(player, f.Item, f.How, !carriedNow.Contains(f.Item), f.Origin));
            list.Remove(f);
        }
        return due;
    }

    /// <summary>A player left: what waits for them is dropped. Returns those items (they went through the intake).</summary>
    public IReadOnlyList<ItemKey> Forget(EntityId player) =>
        _fresh.Remove(player, out var list) ? list.Select(f => f.Item).ToList() : [];

    public void Clear() => _fresh.Clear();
}

/// <summary>What the salvage intake remembers of each item (entity and stamp): the first sim step a player was seen
/// carrying it, whether the rules took it, and whether it went through the intake already (settled, or left before it
/// settled). An item comes through once: later evidence (a move result, an event, a followed chest) never brings it back.
/// An item someone was seen carrying is never new world gear when it comes back as the same item (it went into a chest
/// and out again), whichever way it comes: each way asks at its own moment of capture, so a sighting of real loot after
/// it arrived never turns it away. Auto Loot's move asks with the history's mark as the loop sent it (no step number:
/// Kiln may run the move in that very step, and its own items-received event then comes before its answer), a followed
/// chest when its gear is noted, Kiln's items-received event with the step its commit was in. A step's sighting may come
/// after the commit it names, so a sighting in the event's own step rejects it too: missing a new piece is acceptable,
/// ruling an owned one is not. This history is kept in memory for this server session only: it keeps the marks of gear
/// out of chests and corpses sensible, and those are never salvaged by a rule (SalvageOrigin).
/// It also holds which items a rule may still salvage: ground loot (<see cref="Ground"/>), each for the player whose pickup
/// it was, only while nothing else happens to that very item. Any other arrival of it (out of a chest, by Auto Loot, from
/// another player), a sighting in world loot or in another player's hands, or a look at its player's inventories without
/// it ends that for good (<see cref="NotGround"/>): it is mark-only from then on, whatever the rules queued already.
/// What is remembered lasts exactly as long as the item: it ends only when the item is known to be gone (salvaged here,
/// its entity no longer exists or now names another item: <see cref="Sweep"/>, or its id seen carried with a newer
/// stamp), never because it got old, so missing history never reads as new loot.</summary>
public sealed class SalvageIdentities
{
    private sealed class Entry
    {
        public ulong? Seen;     // the first sim step it was seen carried in
        public ulong Order;     // that first sighting's place among all sightings (1, 2, ...); 0: never seen carried
        public bool Ruled, Done;
        public bool NoGround;   // it was ground loot and something else happened to it: never ground loot again
    }

    private ulong _sightings;   // how many first sightings there were: the history's mark

    private readonly Dictionary<ItemKey, Entry> _items = new();
    private readonly Dictionary<EntityId, List<ulong>> _stamps = new();   // the stamps remembered for each entity id
    private readonly Dictionary<ItemKey, EntityId> _ground = new();        // ground loot a rule may salvage, by whose pickup
    private readonly List<ItemKey> _sweep = [];                            // this round of the sweep, in turn
    private int _sweepAt;

    /// <summary>How many items are remembered.</summary>
    public int Count => _items.Count;

    private Entry Get(ItemKey k)
    {
        if (_items.TryGetValue(k, out var e)) return e;
        _items[k] = e = new Entry();
        if (!_stamps.TryGetValue(k.Entity, out var stamps)) _stamps[k.Entity] = stamps = [];
        stamps.Add(k.Stamp);
        return e;
    }

    private void Remove(ItemKey k)
    {
        _ground.Remove(k);
        if (!_items.Remove(k)) return;
        if (_stamps.TryGetValue(k.Entity, out var stamps) && stamps.Remove(k.Stamp) && stamps.Count == 0) _stamps.Remove(k.Entity);
    }

    /// <summary>Someone carries these items in this step. Each is alive now, so another stamp remembered for its id names
    /// an item that is gone.</summary>
    public void Saw(IEnumerable<ItemKey> carried, ulong step)
    {
        foreach (var k in carried)
        {
            if (k.Entity.IsNone) continue;
            if (_stamps.TryGetValue(k.Entity, out var stamps))
                foreach (var other in stamps.Where(s => s != k.Stamp).ToList()) Remove(k with { Stamp = other });
            First(Get(k), step);
        }
    }

    /// <summary>The item's first sighting; false when it was seen carried before.</summary>
    private bool First(Entry e, ulong step)
    {
        if (e.Order != 0) return false;
        e.Seen = step;
        e.Order = ++_sightings;
        return true;
    }

    /// <summary>How far the history goes now: an item first seen carried later is past this mark. Auto Loot's loop takes
    /// it as it sends a move (<see cref="SeenBy"/>), whatever step Kiln then runs the move in.</summary>
    public ulong Mark => _sightings;

    /// <summary>This very item was seen carried before the history reached <paramref name="mark"/>: not by the move or
    /// pickup that brought it, which came after.</summary>
    public bool SeenBy(ItemKey item, ulong mark) => _items.TryGetValue(item, out var e) && e.Order != 0 && e.Order <= mark;

    /// <summary>This item entered someone's inventories in this step (Kiln's items-received event): seen carried then.
    /// It may be gone by now, so the other stamps remembered for its id stay. True: seen carried for the first time.</summary>
    public bool Entered(ItemKey item, ulong step)
    {
        if (item.Entity.IsNone) return false;
        var e = Get(item);
        if (e.Seen is not { } seen) return First(e, step);
        e.Seen = Math.Min(seen, step);
        return false;
    }

    /// <summary>This very item was seen carried in <paramref name="step"/> or before.</summary>
    public bool HeldBefore(ItemKey item, ulong step) => _items.TryGetValue(item, out var e) && e.Seen is { } s && s <= step;

    /// <summary>This very item was seen carried at any time so far (asked while it lies in world loot: any sighting
    /// comes from before it went in).</summary>
    public bool SeenCarried(ItemKey item) => _items.TryGetValue(item, out var e) && e.Order != 0;

    /// <summary>This item came off the ground into <paramref name="player"/>'s inventories (Kiln's items-received event: the
    /// game made it at that pickup, from a loose item Kiln says the game made): ground loot while nothing else happens to
    /// it. False when it lost that already (it is never ground loot again).</summary>
    public bool Ground(ItemKey item, EntityId player)
    {
        if (item.Entity.IsNone || !player.IsPlayer) return false;
        var e = Get(item);
        if (e.NoGround) return false;
        _ground[item] = player;
        return true;
    }

    /// <summary>Something else happened to this very item: no rule salvages it any more, for good (also when it was no
    /// ground loot yet: a pickup event that came late never makes it one).</summary>
    public void NotGround(ItemKey item)
    {
        if (item.Entity.IsNone) return;
        _ground.Remove(item);
        Get(item).NoGround = true;
    }

    /// <summary>A rule may salvage this very item for <paramref name="player"/>: it is ground loot of their pickup.</summary>
    public bool IsGround(ItemKey item, EntityId player) => _ground.TryGetValue(item, out var p) && p == player;

    /// <summary>Whose ground loot this item is; null when it is none.</summary>
    public EntityId? GroundOf(ItemKey item) => _ground.TryGetValue(item, out var p) ? p : null;

    /// <summary>The ground loot of <paramref name="player"/>'s pickups.</summary>
    public IReadOnlyList<ItemKey> GroundBy(EntityId player) => _ground.Where(g => g.Value == player).Select(g => g.Key).ToList();

    /// <summary>The rules take the item now; false when they had it already (once per item).</summary>
    public bool Rule(ItemKey item)
    {
        if (item.Entity.IsNone) return false;
        var e = Get(item);
        if (e.Ruled) return false;
        e.Ruled = e.Done = true;
        return true;
    }

    /// <summary>The item went through the intake (settled, or left before it settled).</summary>
    public void Consumed(ItemKey item)
    {
        if (!item.Entity.IsNone) Get(item).Done = true;
    }

    /// <summary>The rules took the item already.</summary>
    public bool IsRuled(ItemKey item) => _items.TryGetValue(item, out var e) && e.Ruled;

    /// <summary>The item went through the intake already (ruled or consumed): it never comes in again.</summary>
    public bool IsDone(ItemKey item) => _items.TryGetValue(item, out var e) && e.Done;

    /// <summary>The item is gone for good (salvaged here).</summary>
    public void Gone(ItemKey item) => Remove(item);

    /// <summary>Checks up to <paramref name="budget"/> remembered items, in turn, and forgets those Kiln says are gone
    /// (<paramref name="alive"/>: false; true or null, unknown, keep it). Returns how many it forgot.</summary>
    public int Sweep(Func<ItemKey, bool?> alive, int budget)
    {
        var forgot = 0;
        for (var n = 0; n < budget && _items.Count > 0; n++)
        {
            if (_sweepAt >= _sweep.Count)
            {
                _sweep.Clear();
                _sweep.AddRange(_items.Keys);
                _sweepAt = 0;
            }
            var k = _sweep[_sweepAt++];
            if (!_items.ContainsKey(k)) continue;
            if (alive(k) == false)
            {
                Remove(k);
                forgot++;
            }
        }
        return forgot;
    }
}
