// SPDX-License-Identifier: MIT
// Salvage's pure rules. Salvaging gear into runes is the game's own item menu Trash (ItemActionType 2): the server's
// handler destroys the slot and adds the yield in one transaction. Its yield, as that handler computes it (server
// 26430253, functions 0x93bab0 and the upgrade cost 0x93fa30), is SalvageFormula. The rest: the rules for new
// pickups (SalvageRules), what is never salvaged (SalvageCheck), the ledger that keeps a salvage whole across a save
// (SalvageLedger), and which pieces of new gear are world loot for the rules (SalvageHandTakes, SalvageSettle). No Kiln
// calls.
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

/// <summary>Why an item may not be salvaged; None = it may.</summary>
public enum SalvageBlock : byte { None, Equipped, Kept, Quest, Gem, NoPerks, Elsewhere, NoYield, Changed, NoRoom, NoAccount, Stopped }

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

    /// <summary>The gear the player carries now: the watched items that arrived (each once, with how it came); every
    /// item is noted as carried.</summary>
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
        }
        return arrived;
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

    /// <summary>A settled arrival: the item and how it arrived. <see cref="Left"/>: it was no longer carried (the rules
    /// leave it).</summary>
    public readonly record struct Due(EntityId Player, ItemKey Item, string How, bool Left);

    private sealed record Fresh(ItemKey Item, string How, long DueMs);

    private readonly Dictionary<EntityId, List<Fresh>> _fresh = new();

    public bool Pending(EntityId player) => _fresh.TryGetValue(player, out var l) && l.Count > 0;

    /// <summary>This item arrived and waits to settle.</summary>
    public bool Waiting(EntityId player, ItemKey item) => _fresh.TryGetValue(player, out var l) && l.Any(f => f.Item == item);

    public IEnumerable<EntityId> Players => _fresh.Where(p => p.Value.Count > 0).Select(p => p.Key).ToList();

    /// <summary>World gear arrived: this very item. One that waits already is not added again.</summary>
    public void Arrived(EntityId player, ItemKey item, string how)
    {
        if (!player.IsPlayer || item.Entity.IsNone) return;
        if (!_fresh.TryGetValue(player, out var list)) _fresh[player] = list = [];
        if (list.Any(f => f.Item == item)) return;
        list.Add(new Fresh(item, how, clock.NowMs + SettleMs));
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
            due.Add(new Due(player, f.Item, f.How, !carriedNow.Contains(f.Item)));
            list.Remove(f);
        }
        return due;
    }

    public void Forget(EntityId player) => _fresh.Remove(player);

    public void Clear() => _fresh.Clear();
}

/// <summary>The gear players were seen carrying, each item (entity and stamp) with the first sim step it was seen in.
/// Kiln's items-received event names an item as it enters a player's inventories; one a player already carried in that
/// step or an earlier one (it left and came back) is never new world gear. A step's sighting may come after the commit
/// it names, so a sighting in the event's own step rejects it too: missing a new piece is acceptable, ruling an owned
/// one is not. History lasts as long as the item: it ends only when the item is known to be gone (salvaged here, or its
/// entity id now names a newer item), never because it got old, so missing history is never read as new loot.</summary>
public sealed class SalvageSightings
{
    private readonly Dictionary<EntityId, (ulong Stamp, ulong First)> _seen = new();   // by item entity: the live item's

    /// <summary>How many items are remembered.</summary>
    public int Count => _seen.Count;

    /// <summary>Someone carries these items in this step.</summary>
    public void Saw(IEnumerable<ItemKey> carried, ulong step)
    {
        foreach (var k in carried)
        {
            if (k.Entity.IsNone) continue;
            if (_seen.TryGetValue(k.Entity, out var s) && s.Stamp == k.Stamp) continue;
            _seen[k.Entity] = (k.Stamp, step);   // first seen; a new stamp on the id: the item it named before is gone
        }
    }

    /// <summary>This very item was seen carried in <paramref name="step"/> or before.</summary>
    public bool HeldBefore(ItemKey item, ulong step) =>
        _seen.TryGetValue(item.Entity, out var s) && s.Stamp == item.Stamp && s.First <= step;

    /// <summary>The item is gone for good (salvaged): its history ends.</summary>
    public void Destroyed(ItemKey item)
    {
        if (_seen.TryGetValue(item.Entity, out var s) && s.Stamp == item.Stamp) _seen.Remove(item.Entity);
    }
}

/// <summary>Loot Leveler's copies, each paired with the looted piece it replaced. Loot Leveler swaps world gear for a
/// levelled copy as it lands; its give alone says only who gave it, not what it replaced, and it may as well replace a
/// piece the player took out of their own chest. So a copy meets the rules only when it pairs one to one with a piece
/// proven to be world loot of the same player (named exactly by Auto Loot's move result, by followed world loot, or by a
/// pickup event) that left the player within <see cref="WindowMs"/> of arriving and of the give, and that the rules did
/// not take. A copy that finds no such piece within <see cref="WindowMs"/> is left to the player.</summary>
public sealed class SalvageReplacements(IClock clock)
{
    public const long WindowMs = 2000;

    private sealed class Original(ItemKey key, long namedMs, long? goneMs)
    {
        public ItemKey Key { get; } = key;
        public long NamedMs { get; } = namedMs;
        public long? GoneMs { get; set; } = goneMs;
    }

    private sealed record Copy(ItemKey Key, long GivenMs);

    private readonly Dictionary<EntityId, List<Original>> _originals = new();
    private readonly Dictionary<EntityId, List<Copy>> _copies = new();

    /// <summary>The players with a piece or a copy waiting.</summary>
    public IReadOnlyList<EntityId> Players => _originals.Keys.Union(_copies.Keys).ToList();

    /// <summary>A piece proven world loot of this player arrived; <paramref name="carried"/>: it is still there.</summary>
    public void Proven(EntityId player, ItemKey key, bool carried)
    {
        if (key.Entity.IsNone) return;
        if (!_originals.TryGetValue(player, out var list)) _originals[player] = list = [];
        if (list.Any(o => o.Key == key)) return;
        list.Add(new Original(key, clock.NowMs, carried ? null : clock.NowMs));
    }

    /// <summary>A leveling mod gave the player this piece.</summary>
    public void Given(EntityId player, ItemKey copy)
    {
        if (copy.Entity.IsNone) return;
        if (!_copies.TryGetValue(player, out var list)) _copies[player] = list = [];
        if (list.Any(c => c.Key == copy)) return;
        list.Add(new Copy(copy, clock.NowMs));
    }

    /// <summary>The rules took this piece, or it is gone for good: it is no replaced piece.</summary>
    public void Forget(ItemKey key)
    {
        foreach (var list in _originals.Values) list.RemoveAll(o => o.Key == key);
    }

    public void Forget(EntityId player)
    {
        _originals.Remove(player);
        _copies.Remove(player);
    }

    /// <summary>What the player carries now: proven pieces that left are noted, waiting copies pair with them (each
    /// piece once, the earliest gone first), and what is too old to pair is dropped. Paired: the copies for the rules;
    /// Unpaired: copies that found no piece in time (left to the player).</summary>
    public (IReadOnlyList<ItemKey> Paired, IReadOnlyList<ItemKey> Unpaired) Pair(EntityId player, IReadOnlyCollection<ItemKey> carried)
    {
        var now = clock.NowMs;
        var originals = _originals.GetValueOrDefault(player) ?? [];
        foreach (var o in originals)
            if (o.GoneMs is null && !carried.Contains(o.Key)) o.GoneMs = now;
        var paired = new List<ItemKey>();
        var unpaired = new List<ItemKey>();
        if (_copies.TryGetValue(player, out var copies))
        {
            foreach (var c in copies.ToList())
            {
                var match = originals
                    .Where(o => o.GoneMs is { } gone && gone - o.NamedMs <= WindowMs && Math.Abs(gone - c.GivenMs) <= WindowMs)
                    .OrderBy(o => o.GoneMs).FirstOrDefault();
                if (match is not null)
                {
                    originals.Remove(match);
                    copies.Remove(c);
                    paired.Add(c.Key);
                }
                else if (now - c.GivenMs > WindowMs)
                {
                    copies.Remove(c);
                    unpaired.Add(c.Key);
                }
            }
            if (copies.Count == 0) _copies.Remove(player);
        }
        // a piece that stayed past the window was not replaced as it landed; one gone longer ago pairs with nothing more
        originals.RemoveAll(o => o.GoneMs is not { } gone ? now - o.NamedMs > WindowMs : gone - o.NamedMs > WindowMs || now - gone > WindowMs);
        if (originals.Count == 0) _originals.Remove(player);
        return (paired, unpaired);
    }
}
