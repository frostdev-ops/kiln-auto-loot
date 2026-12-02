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
    private long _nextSettleMs;
    private SalvageIntake? _intake;   // world gear for the rules, each piece once and only by its exact identity
    private ModSpawns? _spawns;       // what mods spawned through Kiln: a ground pickup from one is no proof of loot
    private long _nextTrackedMs;
    private SalvageAutoRules? _rules;
    private long _nextHandMs;
    private ulong _step;   // the sim step of the last tick
    private readonly IClock _clock;
    private readonly Dictionary<EntityId, SalvageOutcome> _last = new();
    private readonly List<(EntityId Player, EntityId Item, int Predicted, int Before, long DueMs, string Name)> _checks = [];
    private InstanceKey<SalvageMark>? _key;
    private KilnSalvageWorld? _world;
    private SalvageJobs? _jobs;
    private readonly SalvageTokens _tokens = new();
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
    }

    /// <summary>Kiln's items-received event runs in this world (Kiln 0.2.0-dev.32.11 or newer, subscribed, available at
    /// the world's start): the rules also take ground pickups (<see cref="Received"/>).</summary>
    public bool ReceivedEventsOn { get; set; }

    /// <summary>Kiln's EntitySpawnedEvent is subscribed (<see cref="Spawned"/>, only with automatic salvage on): loose
    /// items mods spawned through Kiln are followed, and a ground pickup from one is never ground loot. Off (0.2.21:
    /// AutoSalvage is off) nothing is followed and no Kiln call is made for it; every pickup's source is unknown anyway
    /// until Kiln names it (fail closed).</summary>
    public bool SpawnsFollowed { get; set; }

    /// <summary>Spawns checked against the world per tick (ModSpawns.Sweep).</summary>
    internal const int SpawnSweepBudget = 32;

    /// <summary>How often Kiln's list of what it spawned (Spawn.Tracked: earlier sessions, ids found again after a
    /// restart) is read again.</summary>
    internal const long TrackedEveryMs = 5_000;

    /// <summary>At the world's start. The key is declared once per process.</summary>
    public void StartWorld()
    {
        try
        {
            _key ??= InstanceData.Key<SalvageMark>("salvage", new InstanceKeyOptions { Persist = Persist.World });
        }
        catch (Exception e) { _log($"salvage: no item data ({e.Message}): salvage is off in this world"); }
        _world = new KilnSalvageWorld(_data, _clock, _key, _log);
        _jobs = Jobs(new SalvageLedger());
        _ledgerLoaded = _resolved = _mismatch = _ledgerBad = false;
        _checks.Clear();
        _last.Clear();
        _tokens.Clear();
        _intake = new SalvageIntake(_world, new SalvageSettle(_clock), new SalvageHandTakes(_clock), _log);
        _spawns = new ModSpawns(_clock);
        _nextTrackedMs = 0;
        // a rule's salvage: taken only by Kiln's checked take, and only while the item is still ground loot of this player
        // (asked again right before the take: a chest round trip meanwhile ends it)
        _rules = new SalvageAutoRules(_intake, Ready, _settingsOf, item => SalvageFormula.KindOf(_world?.SlotTypeOf(item)),
            (player, item) => _world?.Change(player, [item.ItemEntity], m => { if (!m.Kept) m.Marked = true; }),
            (player, item) => _jobs?.EnqueueRule(player, [item.Key], outcome => _last[player] = outcome,
                k => _intake?.MaySalvage(player, k) == true),
            () => SalvageAutoRules.Off(AutoSalvage.On, CheckedTakes.Available), _log);
        var b = _world.Balancing;
        _log(b is null ? "salvage: the game's BalancingTable could not be read: salvage is off in this world"
            : $"salvage: yield data seed {b.Seed}, creep {b.Creep}, trash {b.TrashStart}..{b.TrashEnd}, factors {b.WeaponsShield}/{b.Armor}/{b.Rings}, rune item {_world.RuneItem}");
    }

    /// <summary>The salvage queue: it asks whether salvage still runs before each take, and a salvaged item's history
    /// ends with it.</summary>
    private SalvageJobs Jobs(SalvageLedger ledger) =>
        new(_world!, ledger, () => Ready() == SalvageReady.Ready, item => _intake?.Destroyed(item.Key), AutoSalvage.On);

    public void StopWorld()
    {
        if (_world is not null) _world.Stopped = true;
        _jobs?.Reset();
        _jobs = null;
        _world = null;
        _intake = null;
        _spawns = null;
        _rules = null;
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

    /// <summary>How far the salvage rules' history of carried items goes now (Auto Loot's loop asks as it sends a move);
    /// null while there is no world.</summary>
    public ulong? HistoryMark => _intake?.Mark;

    /// <summary>Each sim step (<paramref name="step"/>: TickInfo.Step).</summary>
    public void Tick(ulong step)
    {
        _step = step;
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
                _jobs = Jobs(saved);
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
        FollowSpawns();
        Settle();
    }

    /// <summary>A mod spawned this entity through Kiln (EntitySpawnedEvent).</summary>
    public void Spawned(EntityId entity) => _spawns?.Add(entity);

    /// <summary>What mods spawned through Kiln: its own list now and then (spawns of earlier sessions, found again after a
    /// restart), and the ones gone for long enough forgotten.</summary>
    private void FollowSpawns()
    {
        if (_spawns is null || !SpawnsFollowed) return;
        if (_clock.NowMs >= _nextTrackedMs)
        {
            _nextTrackedMs = _clock.NowMs + TrackedEveryMs;
            // empty when Kiln's native spawn table is absent: nothing is then known as a mod's, and nothing becomes the
            // game's either (only Kiln's own word on a pickup's origin does)
            try
            {
                foreach (var t in Spawn.Tracked)
                    if (t.IsLive) _spawns.Add(t.Entity);
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { }
        }
        _spawns.Sweep(Exists, SpawnSweepBudget);
    }

    private static bool? Exists(EntityId entity)
    {
        try { return Spawn.Exists(entity); }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { return null; }
    }

    /// <summary>A player opened something (a chest's screen): a world chest's gear is followed for 2 minutes, so what
    /// the player takes out by hand meets the rules (no pickup note comes for a drag or Take all).</summary>
    public void Opened(EntityId player, EntityId host) => Follow(player, host, "opened");

    /// <summary>A loot interaction before the game's loot program runs (the player's own E, Auto Loot's loot-all): the
    /// gear in world loot is followed the same way (the pickup note of a loot-all names no item entity).</summary>
    public void Looted(EntityId player, EntityId host) => Follow(player, host, "looted");

    private void Follow(EntityId player, EntityId host, string how)
    {
        if (_world is null || _intake is null || !player.IsPlayer || host.IsNone || !IsWorldSource(host)) return;
        if (Ready() != SalvageReady.Ready || SalvageRules.Parse(_settingsOf(player).SalvageRules).Count == 0) return;
        _intake.Source(player, host, how);
    }

    private void HandTakes()
    {
        if (_intake is null || _clock.NowMs < _nextHandMs) return;
        _nextHandMs = _clock.NowMs + 500;
        // what each player carries now, the items' history (an item they carried in an earlier step is theirs, also when
        // it comes back out of world loot): noted whether or not salvage runs right now, so gear right after it starts
        // again meets every sighting
        var note = _world is not null;
        foreach (var p in Kiln.Players.All)
        {
            if (note && p.State == PlayerState.InGame) _intake.Note(p.Entity, _step);   // followed gear included
            else if (_intake.Watching(p.Entity)) _intake.Look(p.Entity);
        }
        _intake.Sweep();   // what the intake remembers of items gone since (trashed, salvaged, unloaded)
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
            // marks and Keep go by the item entity (a token's low 32 bits), in the sender's own backpack only; salvage
            // goes only by the very item a token was given for (Exact)
            var items = tokens.Select(t => new EntityId((uint)t)).ToList();
            // an item whose take is out right now keeps its marks until the take answers (Kiln's take does not read Keep)
            var free = kind is SalvageCmd.Mark or SalvageCmd.Unmark or SalvageCmd.Keep or SalvageCmd.Unkeep
                ? Changeable(_jobs, player, items, _log)
                : items;
            switch (kind)
            {
                case SalvageCmd.Mark: _world.Change(player, free, m => { if (!m.Kept) m.Marked = true; }); break;
                case SalvageCmd.Unmark: _world.Change(player, free, m => m.Marked = false); break;
                case SalvageCmd.Keep: _world.Change(player, free, m => { m.Kept = true; m.Marked = false; }); break;
                case SalvageCmd.Unkeep: _world.Change(player, free, m => m.Kept = false); break;
                case SalvageCmd.ClearMarks: _world.ClearMarks(player, _jobs.Taking); break;
                case SalvageCmd.Salvage when ready == SalvageReady.Ready:
                    var exact = Exact(_tokens, player, tokens, _log, out var refused);
                    _jobs.Enqueue(player, exact, outcome =>
                    {
                        if (refused > 0)
                            outcome = outcome with
                            {
                                Skipped = outcome.Skipped + refused,
                                Reason = outcome.Reason == SalvageBlock.None ? SalvageBlock.Changed : outcome.Reason,
                            };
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
        var rows = ready is SalvageReady.NoItemData ? [] : Showing(_world.Rows(player, _tokens.Of), _jobs);
        _last.TryGetValue(player, out var last);
        _send(player, new SalvageStateMsg(ready, _world.RuneItem, _jobs.OwedRunes(player), rows, last, _jobs.Busy(player)));
    }

    /// <summary>The items of a mark or Keep command that may change now: not one whose take is out (the in-flight window,
    /// until Kiln answers the take: Kiln's take does not read Keep, so a Keep then would show as done and the item would
    /// still go). Each refused one is said in kiln.log, and the player's window shows it as being salvaged until the take
    /// answers.</summary>
    internal static IReadOnlyList<EntityId> Changeable(SalvageJobs jobs, EntityId player, IReadOnlyList<EntityId> items,
        Action<string> log)
    {
        var busy = items.Where(jobs.Taking).ToList();
        if (busy.Count == 0) return items;
        log($"salvage: player {player} changed {string.Join(", ", busy)} while being salvaged; refused (try again in a moment)");
        return items.Where(i => !busy.Contains(i)).ToList();
    }

    /// <summary>The very items a Salvage command names: each token read back to the item (entity and stamp) this server
    /// gave it for in a window. Any other token (a bare entity id from an older server's window, a forged or stale one)
    /// names no item and is refused: salvage never takes an item by a guessed identity. Whether the sender holds the item
    /// is read as it starts (SalvageJobs: only their own backpack, so another player's token takes nothing).</summary>
    internal static IReadOnlyList<ItemKey> Exact(SalvageTokens tokens, EntityId player, IReadOnlyList<ulong> sent, Action<string> log,
        out int refused)
    {
        var items = new List<ItemKey>();
        var unknown = new List<ulong>();
        foreach (var t in sent.Distinct())
            if (tokens.Item(t) is { } k) items.Add(k);
            else unknown.Add(t);
        refused = unknown.Count;
        if (refused > 0)
            log($"salvage: player {player} asked to salvage {refused} item(s) by an id this server did not give " +
                $"({string.Join(", ", unknown.Take(8))}); nothing is taken by it");
        return items;
    }

    /// <summary>The window's rows: one whose take is out right now shows as being salvaged (no mark or Keep buttons).</summary>
    internal static SalvageRow[] Showing(SalvageRow[] rows, SalvageJobs jobs) =>
        rows.Select(r => jobs.Taking(new EntityId((uint)r.Token)) ? r with { Block = SalvageBlock.Salvaging } : r).ToArray();

    // ---------------------------------------------------------------- gear from the world, rules

    // world loot: what Auto Loot's tables take, and world loot it leaves to the player (locked chests, camp heaps)
    private bool IsWorldSource(EntityId entity) =>
        Spawn.Inspect(entity) is { Template: { } t } && _data.Templates.IsWorldLoot(t);

    /// <summary>Items arrived with the game's pickup note. It names no item entity, so it brings no gear to the rules by
    /// itself (salvage destroys items: nothing is guessed from the slot it landed in); the followed world loot is looked
    /// for at once.</summary>
    public void Arrived(EntityId receiver)
    {
        if (_intake is null || !receiver.IsPlayer || Ready() != SalvageReady.Ready) return;
        if (_intake.Watching(receiver)) _intake.Look(receiver);
    }

    private void Settle()
    {
        if (_rules is null || _clock.NowMs < _nextSettleMs) return;
        _nextSettleMs = _clock.NowMs + 250;
        _rules.Settle();
    }

    /// <summary>Auto Loot's own slot moves out of a corpse or chest: the loop names each piece of gear its move brought,
    /// by item entity and stamp. World loot or not is what the loop approved when it sent the move: the corpse may be
    /// gone by its answer.</summary>
    public void MovedIn(GearMove move)
    {
        if (_world is null || _jobs is null || _intake is null || !move.Player.IsPlayer || !move.WorldLoot || Ready() != SalvageReady.Ready) return;
        if (SalvageRules.Parse(_settingsOf(move.Player).SalvageRules).Count == 0) return;
        foreach (var gear in move.Gear) _intake.Moved(move, gear, "auto loot");
    }

    /// <summary>Kiln's items-received event (Kiln 0.2.0-dev.32.11 or newer), which names each piece of gear by item entity
    /// and stamp: a piece picked up loose from the ground (the game's own pickup: "pickup") goes to the rules once it
    /// settled (marked: AutoSalvage is off; ground loot only when Kiln names the game as the loose item's maker,
    /// ReceivedEvents.SourceOf). Anything
    /// else is left: gear out of another inventory (Auto Loot's move results and the followed world loot cover world chests
    /// and corpses), crafting, and gear any mod gives (Loot Leveler's copies included). Every piece any player receives,
    /// however, is in the items' history from then on, and any arrival but its own pickup ends its ground eligibility: put
    /// into a chest or another player's hands and taken back it is chest gear, also before the next 500 ms note.</summary>
    public void Received(ReceivedItem r)
    {
        if (!ReceivedEventsOn || _world is null || _intake is null || !r.Player.IsPlayer) return;
        var pickup = ReceivedEvents.How(r) is { } how && Ready() == SalvageReady.Ready &&
                     SalvageRules.Parse(_settingsOf(r.Player).SalvageRules).Count > 0 ? how : null;
        _intake.Receive(r.Player, r.Item, r.Step, pickup, ReceivedEvents.SourceOf(r, _spawns));
    }

    public void Left(EntityId player)
    {
        _intake?.Forget(player);
        _last.Remove(player);
    }

    // ---------------------------------------------------------------- calibration: the game's own Trash

    /// <summary>A player trashes gear by hand: what the formula says is compared with the runes the game gives.</summary>
    public void Tossed(ItemTossEvent e)
    {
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

