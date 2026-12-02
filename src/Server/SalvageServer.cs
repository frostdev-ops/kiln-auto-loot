// SPDX-License-Identifier: MIT
// The server world's salvage: the players' commands (list, mark, keep, salvage), the rules for gear that arrives from
// the world, the ledger's load and its owed runes, and the calibration against the game's own Trash. Kiln glue only;
// the flow is SalvageJobs, the rules src/Core/Salvage.cs, the yield's game data SalvageData. Tick thread.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;

// kiln.players and kiln.spawn: LootServer starts salvage only where its looting runs, which needs both
#pragma warning disable KILN121

namespace KilnAutoLoot.Server;

/// <summary>What the mod keeps on one item (InstanceData, saved with the world): marked, kept, the ticket of a salvage
/// in flight.</summary>
public sealed class SalvageMark
{
    public bool Marked { get; set; }
    public bool Kept { get; set; }
    public string? Ticket { get; set; }
}

internal sealed class SalvageServer
{
    private const string LedgerKey = "salvage-ledger";
    private readonly Data _data;
    private readonly Func<EntityId, PersonalSettings> _settingsOf;
    private readonly Func<ServerLimits?> _limits;
    private readonly Action<EntityId, SalvageStateMsg> _send;
    private readonly Action<string> _log;
    private readonly SalvageSources _sources;
    private readonly SalvageHandTakes _hand;
    private readonly SalvageSettle _settle;
    private long _nextSettleMs;
    private SalvageIntake? _intake;   // the rules see each piece of world gear once (and the item entities they had)
    private long _nextHandMs;
    private readonly IClock _clock;
    private readonly Dictionary<EntityId, SalvageOutcome> _last = new();
    private readonly List<(EntityId Player, EntityId Item, int Predicted, int Before, long DueMs, string Name)> _checks = [];
    private InstanceKey<SalvageMark>? _key;
    private KilnSalvageWorld? _world;
    private SalvageJobs? _jobs;
    private bool _ledgerLoaded, _resolved, _mismatch, _ledgerBad;
    private long _loadedAtMs, _nextOwedMs;

    public SalvageServer(Data data, IClock clock, Func<EntityId, PersonalSettings> settingsOf, Func<ServerLimits?> limits,
        Action<EntityId, SalvageStateMsg> send, Action<string> log)
    {
        _data = data;
        _clock = clock;
        _settingsOf = settingsOf;
        _limits = limits;
        _send = send;
        _log = log;
        _sources = new SalvageSources(clock);
        _hand = new SalvageHandTakes(clock);
        _settle = new SalvageSettle(clock);
    }

    /// <summary>At the world's start. The key is declared once per process.</summary>
    public void StartWorld()
    {
        try { _key ??= InstanceData.Key<SalvageMark>("salvage", new InstanceKeyOptions { Persist = Persist.World }); }
        catch (Exception e) { _log($"salvage: no item data ({e.Message}): salvage is off in this world"); }
        _world = new KilnSalvageWorld(_data, _clock, _key, _log);
        _jobs = new SalvageJobs(_world, new SalvageLedger());
        _ledgerLoaded = _resolved = _mismatch = _ledgerBad = false;
        _checks.Clear();
        _last.Clear();
        _settle.Clear();
        _intake = new SalvageIntake(_world, _settle, _log);
        var b = _world.Balancing;
        _log(b is null ? "salvage: the game's BalancingTable could not be read: salvage is off in this world"
            : $"salvage: yield data seed {b.Seed}, creep {b.Creep}, trash {b.TrashStart}..{b.TrashEnd}, factors {b.WeaponsShield}/{b.Armor}/{b.Rings}, rune item {_world.RuneItem}");
    }

    public void StopWorld()
    {
        if (_world is not null) _world.Stopped = true;
        _jobs?.Reset();
        _jobs = null;
        _world = null;
        _intake = null;
    }

    private SalvageReady Ready()
    {
        if (_limits() is { AllowSalvage: false }) return SalvageReady.Off;
        if (_key is null || _world is null || !Saves.WorldDataReady || !Capabilities.Is("kiln.items") ||
            !Capabilities.Is("saves.instance_data")) return SalvageReady.NoItemData;   // instance data implies items.instances
        if (_ledgerBad) return SalvageReady.NoItemData;
        if (!_resolved) return SalvageReady.Starting;   // the saved ledger is loaded and settled first
        if (_world.Balancing is null || _world.RuneItem == 0) return SalvageReady.NoGameData;
        if (_mismatch) return SalvageReady.Mismatch;
        return SalvageReady.Ready;
    }

    // ---------------------------------------------------------------- tick

    public void Tick()
    {
        if (_jobs is null || _world is null) return;
        if (!_ledgerLoaded && Saves.WorldDataReady)
        {
            _ledgerLoaded = true;
            _loadedAtMs = _clock.NowMs;
            SalvageLedger? saved = null;
            try { saved = Kiln.WorldData.TryGet<SalvageLedger>(LedgerKey, out var l) ? l : null; }
            catch (Exception e)
            {
                // never overwrite it with an empty one: its owed runes would be lost
                _ledgerBad = true;
                _log($"salvage: the saved ledger does not read ({e.Message}); salvage stays off in this world");
            }
            if (saved is not null && saved.Entries.Count > 0)
            {
                _jobs = new SalvageJobs(_world, saved);
                _log($"salvage: ledger has {saved.Entries.Count} open salvage(s) from the last session");
            }
        }
        // the takes in flight at the last save: resolved once the saved item records are back (10 s after the load)
        if (_ledgerLoaded && !_resolved && _clock.NowMs - _loadedAtMs >= 10_000)
        {
            _resolved = true;
            if (_jobs.Ledger.Entries.Any(e => e.State == LedgerState.Taking))
            {
                var (dropped, owed) = _jobs.Ledger.ResolveAfterLoad(TicketExists);
                _world.SaveLedger(_jobs.Ledger);
                _log($"salvage: after the load {dropped} salvage(s) kept their item (nothing owed), {owed} lost it (runes owed)");
            }
        }
        _jobs.Pump();
        if (_resolved && _clock.NowMs >= _nextOwedMs && _jobs.Ledger.Entries.Count > 0)
        {
            _nextOwedMs = _clock.NowMs + 5000;
            foreach (var p in Kiln.Players.All)
                if (p.State == PlayerState.InGame) _jobs.PayOwed(p.Entity);
        }
        RunChecks();
        HandTakes();
        Settle();
    }

    /// <summary>A player opened something (a chest's screen): a world chest's gear is watched for 2 minutes, so what
    /// the player takes out by hand meets the rules (no pickup note comes for a drag or Take all).</summary>
    public void Opened(EntityId player, EntityId host)
    {
        if (_world is null || !player.IsPlayer || host.IsNone) return;
        var world = IsWorldSource(host);
        if (world || HasInventory(host)) _sources.Looted(player, host, world);   // also a tombstone or a built chest
        // a swap through the player's own storage is theirs (world loot opened by E or by hand keeps its replacements: the
        // next corpse looted right after must not cost the last one its copy)
        if (!world && HasInventory(host)) _settle.Opened(player);
        if (Ready() != SalvageReady.Ready || SalvageRules.Parse(_settingsOf(player).SalvageRules).Count == 0 || !world) return;
        _hand.Backpack(player, _world.BackpackEntities(player));   // what the player carries now is never "taken"
        var gear = _world.GearIn(host);
        _hand.Opened(player, host, gear);
        if (gear.Count > 0) _log($"salvage: player {player} opened world loot {host} with {gear.Count} gear; watching what they take by hand");
    }

    private void HandTakes()
    {
        if (_world is null || _clock.NowMs < _nextHandMs) return;
        _nextHandMs = _clock.NowMs + 500;
        foreach (var p in Kiln.Players.All)
        {
            if (!_hand.Watching(p.Entity)) continue;
            foreach (var entity in _hand.Backpack(p.Entity, _world.BackpackEntities(p.Entity)))
                if (_world.Read(p.Entity, entity) is { } item) _intake?.Fresh(p.Entity, item, "by hand");
        }
    }

    private bool TicketExists(string ticket)
    {
        if (_key is null) return true;   // cannot tell: keep the item's side (no duplicate)
        try
        {
            foreach (var (_, mark) in InstanceData.All(_key))
                if (mark?.Ticket == ticket) return true;
            foreach (var parked in InstanceData.Parked(_key))
                if (parked.Value?.Ticket == ticket) return true;
            return false;
        }
        catch (Exception e)
        {
            _log($"salvage: could not look for ticket {ticket} ({e.Message}); keeping the item's side");
            return true;
        }
    }

    // ---------------------------------------------------------------- commands

    public void Command(EntityId player, SalvageCmd kind, IReadOnlyList<ulong> tokens)
    {
        if (_world is null || _jobs is null) return;
        var ready = Ready();
        if (ready == SalvageReady.Ready || kind == SalvageCmd.List)
        {
            var items = tokens.Select(t => new EntityId((uint)t)).ToList();
            switch (kind)
            {
                case SalvageCmd.Mark: _world.Change(player, items, m => { if (!m.Kept) m.Marked = true; }); break;
                case SalvageCmd.Unmark: _world.Change(player, items, m => m.Marked = false); break;
                case SalvageCmd.Keep: _world.Change(player, items, m => { m.Kept = true; m.Marked = false; }); break;
                case SalvageCmd.Unkeep: _world.Change(player, items, m => m.Kept = false); break;
                case SalvageCmd.ClearMarks: _world.ClearMarks(player); break;
                case SalvageCmd.Salvage when ready == SalvageReady.Ready:
                    _jobs.Enqueue(player, items, outcome =>
                    {
                        _last[player] = outcome;
                        _log($"salvage: player {player} asked for {items.Count}: salvaged {outcome.Salvaged} (+{outcome.Runes} runes), " +
                             $"skipped {outcome.Skipped}{(outcome.Skipped > 0 ? $" ({outcome.Reason})" : "")}");
                        SendState(player);
                    });
                    break;
            }
        }
        SendState(player);
    }

    public void SendState(EntityId player)
    {
        if (_world is null || _jobs is null) return;
        var ready = Ready();
        var rows = ready is SalvageReady.NoItemData ? [] : _world.Rows(player);
        _last.TryGetValue(player, out var last);
        _send(player, new SalvageStateMsg(ready, _world.RuneItem, _jobs.OwedRunes(player), rows, last, _jobs.Busy(player)));
    }

    // ---------------------------------------------------------------- gear from the world, rules

    /// <summary>A loot interaction (the player's own E, or Auto Loot's): notes the host as a world source when Auto
    /// Loot's tables know its template (corpses, world chests, ground pickups).</summary>
    public void Looted(EntityId player, EntityId host)
    {
        if (!player.IsPlayer || host.IsNone) return;
        var world = IsWorldSource(host);
        if (!world && !HasInventory(host)) return;   // a pickup the tables do not know: neither world nor private storage
        _sources.Looted(player, host, world);
    }

    // world loot: what Auto Loot's tables take, and world loot it leaves to the player (locked chests, camp heaps)
    private bool IsWorldSource(EntityId entity) =>
        Spawn.Inspect(entity) is { Template: { } t } && _data.Templates.IsWorldLoot(t);

    /// <summary>Items arrived with the game's pickup note (a loot-all, a take from a chest's screen, a hand take, a
    /// walk-over pickup, and since 0.2.21 Auto Loot's own slot moves where Kiln moves like a pickup): gear from the world
    /// a player's rules may mark or salvage. The source is judged by SalvageSources.Judge: never crafting output, a
    /// trade, a tombstone or a built chest. A piece the move's ledger brings as well counts once (SalvageIntake).</summary>
    public void Arrived(ItemPickupEvent e)
    {
        if (_world is null || _jobs is null || _intake is null || !e.Receiver.IsPlayer || Ready() != SalvageReady.Ready) return;
        if (!_data.Items.TryGet(e.ItemId, out var row) || !GearRules.IsGear(row)) return;
        if (SalvageRules.Parse(_settingsOf(e.Receiver).SalvageRules).Count == 0) return;
        // read in the very slot the pickup landed in: another mod may have swapped it for a new item already (Loot
        // Leveler's next tier), and the same kind of gear there is that copy
        if (_intake.Landed(e.Receiver, e.ItemId, KilnSalvageWorld.SlotOf(e.SlotInventory, e.SlotIndex)) is not { } item) return;
        if (item.Block == SalvageBlock.NoPerks) return;   // grenades and other "weapons" without upgrades: nothing to say
        var verdict = _sources.Judge(e.Receiver, e.Source, e.Source.IsPlayer && e.Source != e.Receiver, LiveWorld(e.Source));
        if (verdict != SourceVerdict.World)
        {
            _settle.Explained(item.ItemEntity);
            _log($"salvage: rules leave {item.Name} for player {e.Receiver}: it came from {verdict switch
            {
                SourceVerdict.Crafted => "crafting",
                SourceVerdict.Player => "another player",
                _ => "a tombstone or a chest that is not world loot",
            }} ({e.Source})");
            return;
        }
        _intake.Fresh(e.Receiver, item, "pickup");
    }

    private void Settle()
    {
        if (_intake is null || _clock.NowMs < _nextSettleMs) return;
        _nextSettleMs = _clock.NowMs + 250;
        foreach (var (player, item, how) in _intake.Settled()) ApplyRules(player, item, how);
    }

    /// <summary>The source still exists: is it world loot Auto Loot's tables know (true) or something else (false)?
    /// Null when it is gone (a pickup taken, a loot bag emptied).</summary>
    private bool? LiveWorld(EntityId source)
    {
        if (source.IsNone || Spawn.Inspect(source) is not { Template: { } t }) return null;
        if (_data.Templates.IsWorldLoot(t)) return true;
        return HasInventory(source) ? false : null;   // storage the tables do not know; else a pickup of some kind
    }

    private static bool HasInventory(EntityId e)
    {
        try { return World.Has(e, "InventorySetup"); }
        catch (Exception) { return false; }
    }

    /// <summary>Before the loop's gear slot moves out of a source: the gear the player carries now (their own, never a
    /// copy of what the moves bring), for a player whose rules may take world gear; null otherwise.</summary>
    public IReadOnlySet<ItemKey>? GearBefore(EntityId player, EntityId source, bool worldLoot)
    {
        if (_world is null || _intake is null || !worldLoot || !player.IsPlayer || Ready() != SalvageReady.Ready) return null;
        if (SalvageRules.Parse(_settingsOf(player).SalvageRules).Count == 0) return null;
        return _world.CarriedKeys(player);
    }

    /// <summary>Auto Loot's own slot moves out of a corpse or chest: a plain move brings no pickup note (0.2.0 missed
    /// every such gear), so the loop names the gear it brought and where it landed. A move like a pickup (0.2.21, Kiln
    /// 0.2.0-dev.32.11 or newer) brings the note as well; SalvageIntake counts each piece once. World loot or not is what
    /// the loop approved when it sent the move: the corpse may be gone by its answer.</summary>
    public void MovedIn(GearMove move)
    {
        if (_world is null || _jobs is null || _intake is null || !move.Player.IsPlayer || !move.WorldLoot || Ready() != SalvageReady.Ready) return;
        if (SalvageRules.Parse(_settingsOf(move.Player).SalvageRules).Count == 0) return;
        foreach (var gear in move.Gear) _intake.Moved(move, gear, "auto loot");
    }

    private void ApplyRules(EntityId player, SalvageItem item, string how)
    {
        if (_world is null || _jobs is null || _intake is null) return;
        var s = _settingsOf(player);
        var kind = SalvageFormula.KindOf(_world.SlotTypeOf(item.Item));
        // salvage may have stopped while the item settled (the server's AllowSalvage off, a calibration mismatch): asked
        // again now, before anything is marked or a salvage is queued
        var ready = Ready();
        var step = SalvageRuling.Decide(ready, item, SalvageRules.Parse(s.SalvageRules), kind, s.SalvageRuleAction);
        if (step == RuleStep.NotReady)
        {
            _log($"salvage: rules leave {item.Name} for player {player} ({how}): salvage is {ready} now");
            return;
        }
        if (!_intake.Rule(item.Key)) return;   // once per item
        switch (step)
        {
            case RuleStep.Blocked:
                _log($"salvage: rules skip {item.Name} for player {player} ({how}): {item.Block}");
                break;
            case RuleStep.NoRule:
                _log($"salvage: no rule takes {item.Name} for player {player} ({how}; {kind}, rarity {item.Rarity}, level {item.Level})");
                break;
            case RuleStep.Salvage:
                _log($"salvage: rule salvages {item.Name} (level {item.Level}, rarity {item.Rarity}) for player {player} ({how})");
                _jobs.Enqueue(player, [item.ItemEntity], outcome => _last[player] = outcome);
                break;
            default:
                _world.Change(player, [item.ItemEntity], m => { if (!m.Kept) m.Marked = true; });
                _log($"salvage: rule marks {item.Name} (level {item.Level}, rarity {item.Rarity}) for player {player} ({how})" +
                     (step == RuleStep.MarkOnBar ? "; it is on the action bar, salvage it once it is in the backpack" : ""));
                break;
        }
    }

    public void Left(EntityId player)
    {
        _sources.Forget(player);
        _hand.Forget(player);
        _settle.Forget(player);
        _last.Remove(player);
    }

    // ---------------------------------------------------------------- calibration: the game's own Trash

    /// <summary>A player trashes gear by hand: what the formula says is compared with the runes the game gives.</summary>
    public void Tossed(ItemTossEvent e)
    {
        if (!e.Canceled) _settle.Tossed(e.ItemEntity);   // thrown away or dropped: no replacement for it
        if (_world is null || e.How != DiscardKind.Trash || !e.Player.IsPlayer || e.ItemEntity.IsNone || e.Canceled) return;
        if (_world.Read(e.Player, e.ItemEntity) is not { } item || item.Runes <= 0 || _world.RuneItem == 0) return;
        _checks.Add((e.Player, e.ItemEntity, item.Runes, _world.RuneCount(e.Player), _clock.NowMs + 750, item.Name));
    }

    private void RunChecks()
    {
        if (_world is null || _checks.Count == 0) return;
        var now = _clock.NowMs;
        for (var i = _checks.Count - 1; i >= 0; i--)
        {
            var c = _checks[i];
            if (now < c.DueMs) continue;
            _checks.RemoveAt(i);
            if (_world.Read(c.Player, c.Item) is not null) continue;   // still there: the trash did not run
            if (_jobs is not null && (_jobs.Busy(c.Player) || _jobs.Paying(c.Player))) continue;   // our own runes in the count
            var delta = _world.RuneCount(c.Player) - c.Before;
            if (delta == c.Predicted)
                _log($"salvage check: {c.Name} trashed by hand gave {delta} runes, the formula said {c.Predicted}: match");
            else if (delta > c.Predicted || delta <= 0)
                _log($"salvage check: {c.Name} trashed by hand: {delta} runes came in, the formula said {c.Predicted}: unclear " +
                     "(other runes moved at the same time, or the bag was full?)");
            else
            {
                _log($"salvage check: {c.Name} trashed by hand gave {delta} runes, the formula said {c.Predicted}: MISMATCH; " +
                     "salvage stays off in this world. Please report this line.");
                _mismatch = true;
            }
        }
    }
}

/// <summary>What the automatic rules do with one piece of settled world gear.</summary>
internal enum RuleStep
{
    /// <summary>Salvage does not run now (off on the server, a calibration mismatch, no item data): nothing happens.</summary>
    NotReady,
    /// <summary>The item may not be salvaged (kept, worn, a quest item, a gem...): skipped.</summary>
    Blocked,
    NoRule,
    Mark,
    /// <summary>Marked, never salvaged on the action bar: the mark shows once the player moves it into the backpack.</summary>
    MarkOnBar,
    Salvage,
}

internal static class SalvageRuling
{
    /// <summary>The rules' step for <paramref name="item"/> as it is now; salvage's readiness is asked first, as it may
    /// have changed since the item arrived.</summary>
    public static RuleStep Decide(SalvageReady ready, SalvageItem item, IReadOnlyList<SalvageRule> rules, SalvageKind kind, SalvageAction action)
    {
        if (ready != SalvageReady.Ready) return RuleStep.NotReady;
        // the action bar (Elsewhere): new weapons land there when a bar slot is free
        var onBar = item.Block == SalvageBlock.Elsewhere;
        if (item.Block != SalvageBlock.None && !onBar) return RuleStep.Blocked;
        if (SalvageRules.FirstMatch(rules, kind, item.Rarity, item.Level) is null) return RuleStep.NoRule;
        if (onBar) return RuleStep.MarkOnBar;
        return action == SalvageAction.Salvage ? RuleStep.Salvage : RuleStep.Mark;
    }
}
