// SPDX-License-Identifier: MIT
// Salvage requests, one item at a time: check it again, see that its runes fit, write the ledger entry and the item's
// ticket, take the item (the game destroys gear), give the runes. Whether salvage still runs is asked again as each item
// starts and right before its take (the fit check answers later): when it stopped, the request ends and nothing is taken.
// Each item is followed as one particular item (entity and stamp) from its first read to its take: after the fit check
// it is read again, and a different item on that id, a new protection (kept, a gem, worn, quest) or another place or
// yield refuses the take. From then until the take answers the item is being taken (Taking, the in-flight window: Kiln
// runs the take when it gets to it, later behind a backlog, and checks the slot and entity, not Keep), so SalvageServer
// refuses marks and Keep on it in that window. Kiln's take does not look at gems either: an item the queue works on
// (queued, being checked, its take out: Guarded) is refused players' forge actions (SalvageServer.Crafting), so no gem
// goes into it in the in-flight window. A gem another mod sockets by code (Kiln holds only players' forge actions), or
// one put in on a server without Kiln's forge event, in the in-flight window still goes with the item, until Kiln's
// checked take (KilnSalvageWorld.TakeCall) looks at the socket inside the take.
// Runes that do not fit after the take stay owed in the ledger and are paid later (PayOwed). Every Kiln call goes
// through ISalvageWorld, so tests/Offline drives the whole flow with a fake. Tick thread.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;

namespace KilnAutoLoot.Server;

/// <summary>One item as the server reads it now. Holder: whose inventory (the player). Stamp: the stamp kiln.items gave
/// the item (0 when item instances are off); with the item entity it names this item, never a later one that gets its id.</summary>
internal readonly record struct SalvageItem(EntityId Holder, ulong Slot, EntityId ItemEntity, uint Item, int Level, int Rarity,
    SalvageBlock Block, int Runes, string Name, ulong Stamp = 0)
{
    public ItemKey Key => new(ItemEntity, Stamp);
}

internal interface ISalvageWorld
{
    long NowMs { get; }
    /// <summary>The item as it is now in the player's backpack, checked (Block), with its runes; null when it is not there.</summary>
    SalvageItem? Read(EntityId player, EntityId itemEntity);
    ulong SteamIdOf(EntityId player);
    /// <summary>The rune item (BalancingTable.perkCostItem); 0 = unknown.</summary>
    uint RuneItem { get; }
    /// <summary>Writes (or with null removes) the ticket on the item's own saved data. False: it could not.</summary>
    bool SetTicket(EntityId itemEntity, string? ticket);
    void FitsGive(EntityId holder, uint item, int count, Action<bool> fits);
    void Take(SalvageItem item, Action<bool> done);
    void Give(EntityId holder, uint item, int count, Action<bool> done);
    void SaveLedger(SalvageLedger ledger);
    void Log(string line);
}

/// <param name="ready">Salvage runs right now (SalvageServer.Ready, read live); null: always.</param>
/// <param name="destroyed">An item was taken (destroyed) for its runes.</param>
internal sealed class SalvageJobs(ISalvageWorld world, SalvageLedger ledger, Func<bool>? ready = null, Action<SalvageItem>? destroyed = null)
{
    /// <summary>One item of a request: its entity, and its stamp when the request named it (a rule); else the stamp
    /// its first read finds is the one it keeps.</summary>
    private readonly record struct Wanted(EntityId Entity, ulong? Stamp);

    private sealed class Batch(EntityId player, Queue<Wanted> items, Action<SalvageOutcome>? done)
    {
        public EntityId Player { get; } = player;
        public Queue<Wanted> Items { get; } = items;
        public Action<SalvageOutcome>? Done { get; } = done;
        public int Salvaged, Runes, Skipped;
        public SalvageBlock Reason;

        public void Skip(SalvageBlock why)
        {
            Skipped++;
            if (Reason == SalvageBlock.None) Reason = why;
        }
    }

    private readonly Queue<Batch> _batches = new();
    private Batch? _current;
    private bool _inFlight;
    private ItemKey? _taking;   // the item whose take is out: from the last check until the take answers
    private EntityId _working;  // the item started last: worked on while a step of it is out (_inFlight)
    private readonly HashSet<ulong> _paying = [];
    private readonly Dictionary<ulong, int> _payingSteam = new();

    public SalvageLedger Ledger => ledger;

    /// <summary>A request is running or waiting for this player.</summary>
    public bool Busy(EntityId player) => _current?.Player == player || _batches.Any(b => b.Player == player);

    /// <summary>This item's take is out right now (checked a last time, not answered yet): its marks and Keep must wait.</summary>
    public bool Taking(EntityId itemEntity) => _taking is { } k && !itemEntity.IsNone && k.Entity == itemEntity;

    /// <summary>The queue works on this item: it waits in a request, or it was read and a step of it is out (the fit check,
    /// the take, its runes), until it is done or skipped. No gem may go into it meanwhile (SalvageServer.Crafting).</summary>
    public bool Guarded(EntityId itemEntity) =>
        !itemEntity.IsNone && (_inFlight && _working == itemEntity || Waits(_current, itemEntity) ||
                               _batches.Any(b => Waits(b, itemEntity)));

    private static bool Waits(Batch? b, EntityId itemEntity) => b is not null && b.Items.Any(w => w.Entity == itemEntity);

    /// <summary>The player's request (their Salvage tab): items by entity, each the item on that id when it starts.</summary>
    public void Enqueue(EntityId player, IEnumerable<EntityId> items, Action<SalvageOutcome>? done) =>
        Add(player, items.Distinct().Select(e => new Wanted(e, null)), done);

    /// <summary>A rule's request: these very items (entity and stamp).</summary>
    public void Enqueue(EntityId player, IEnumerable<ItemKey> items, Action<SalvageOutcome>? done) =>
        Add(player, items.Distinct().Select(k => new Wanted(k.Entity, k.Stamp)), done);

    private void Add(EntityId player, IEnumerable<Wanted> items, Action<SalvageOutcome>? done)
    {
        _batches.Enqueue(new Batch(player, new Queue<Wanted>(items), done));
        Pump();
    }

    /// <summary>Moves the work on: the next item when none is in flight. Called after every answer and each tick.</summary>
    public void Pump()
    {
        while (!_inFlight)
        {
            if (_current is null)
            {
                if (!_batches.TryDequeue(out _current)) return;
            }
            if (!_current.Items.TryDequeue(out var wanted))
            {
                var b = _current;
                _current = null;
                b.Done?.Invoke(new SalvageOutcome(b.Salvaged, b.Runes, b.Skipped, b.Reason));
                continue;
            }
            Start(_current, wanted);
        }
    }

    /// <summary>Salvage stopped (the server switched it off, the trash check found a mismatch, ...): this item and the
    /// rest of its request end untouched; owed runes are paid as before (PayOwed).</summary>
    private bool Stopped(Batch b)
    {
        if (ready?.Invoke() != false) return false;
        b.Skip(SalvageBlock.Stopped);
        while (b.Items.TryDequeue(out _)) b.Skip(SalvageBlock.Stopped);
        world.Log($"salvage: player {b.Player}'s salvage stopped before its take: nothing was taken");
        return true;
    }

    private void Start(Batch b, Wanted wanted)
    {
        _working = wanted.Entity;
        if (Stopped(b)) return;
        if (world.Read(b.Player, wanted.Entity) is not { } item || (wanted.Stamp is { } stamp && item.Stamp != stamp))
        {
            b.Skip(SalvageBlock.Changed);
            return;
        }
        if (item.Block != SalvageBlock.None)
        {
            b.Skip(item.Block);
            return;
        }
        var rune = world.RuneItem;
        if (rune == 0)
        {
            b.Skip(SalvageBlock.NoYield);
            return;
        }
        _inFlight = true;
        world.FitsGive(b.Player, rune, item.Runes, fits => Guard(b, () =>
        {
            if (!fits)
            {
                // no room for this one's runes: the rest of the request would not fit either
                b.Skip(SalvageBlock.NoRoom);
                while (b.Items.TryDequeue(out _)) b.Skip(SalvageBlock.NoRoom);
                Next();
                return;
            }
            TakeAndGive(b, item, rune);
        }));
    }

    /// <summary>A callback that throws must not stop the queue: the item is skipped (a ledger entry it left is settled
    /// as usual: Taking after a load, Owed by PayOwed) and the next one starts.</summary>
    private void Guard(Batch b, Action body)
    {
        var step = _step;
        try { body(); }
        catch (Exception e)
        {
            if (step != _step)
            {
                // the item was done and a later one failed while it started: that one is gone from the queue
                world.Log($"salvage: starting the next item failed ({e.GetType().Name}: {e.Message}); it is skipped");
                if (_current is { } now) now.Skip(SalvageBlock.Changed);
                if (_inFlight) return;
                Next();
                return;
            }
            world.Log($"salvage: a step failed ({e.GetType().Name}: {e.Message}); the item is skipped");
            b.Skip(SalvageBlock.Changed);
            Next();
        }
    }

    private int _step;

    private void TakeAndGive(Batch b, SalvageItem item, uint rune)
    {
        if (Stopped(b))   // while the fit check ran: before any ledger entry, ticket or take
        {
            Next();
            return;
        }
        // the item again, after the fit check: the very same one, as free to go and where it was, or no take
        var now = world.Read(b.Player, item.ItemEntity);
        if (now is not { } same || same.Key != item.Key || same.Block != SalvageBlock.None || same.Holder != item.Holder ||
            same.Slot != item.Slot || same.Runes != item.Runes)
        {
            var why = now is { Block: not SalvageBlock.None } x && x.Key == item.Key ? x.Block : SalvageBlock.Changed;
            b.Skip(why);
            world.Log($"salvage: player {b.Player}'s {item.Name} changed while its runes were checked ({why}); it is not taken");
            Next();
            return;
        }
        var steam = world.SteamIdOf(b.Player);
        if (steam == 0)
        {
            // owed runes could not find their player again
            b.Skip(SalvageBlock.NoAccount);
            Next();
            return;
        }
        var ticket = ledger.Begin(steam, item.Name, rune, item.Runes, world.NowMs);
        if (!world.SetTicket(item.ItemEntity, ticket))
        {
            ledger.TakeFailed(ticket);
            b.Skip(SalvageBlock.Changed);
            Next();
            return;
        }
        world.SaveLedger(ledger);
        _taking = item.Key;
        world.Take(item, taken =>
        {
            _taking = null;   // answered: gone, or still there and free to change again
            Guard(b, () =>
            {
                if (!taken)
                {
                    ledger.TakeFailed(ticket);
                    world.SetTicket(item.ItemEntity, null);   // the item is still there: no ticket on it
                    world.SaveLedger(ledger);
                    b.Skip(SalvageBlock.Changed);
                    Next();
                    return;
                }
                ledger.Taken(ticket);
                world.SaveLedger(ledger);
                b.Salvaged++;
                destroyed?.Invoke(item);
                world.Give(b.Player, rune, item.Runes, given => Guard(b, () =>
                {
                    if (given)
                    {
                        ledger.Paid(ticket);
                        world.SaveLedger(ledger);
                        b.Runes += item.Runes;
                        world.Log($"salvage: player {b.Player} salvaged {item.Name} (level {item.Level}, rarity {item.Rarity}) -> {item.Runes} runes");
                    }
                    else world.Log($"salvage: player {b.Player} salvaged {item.Name} (level {item.Level}, rarity {item.Rarity}); " +
                                   $"{item.Runes} runes did not fit and are owed (ticket {ticket})");
                    Next();
                }));
            });
        });
    }

    private void Next()
    {
        _step++;
        _inFlight = false;
        Pump();
    }

    /// <summary>A payment of owed runes is running for this player (the Trash check waits for it).</summary>
    public bool Paying(EntityId player) => _payingSteam.TryGetValue(world.SteamIdOf(player), out var n) && n > 0;

    /// <summary>Runes owed to this (online) player: given now, entry by entry; each runs once at a time.</summary>
    public void PayOwed(EntityId player)
    {
        var steam = world.SteamIdOf(player);
        if (steam == 0) return;
        foreach (var e in ledger.OwedTo(steam).ToList())
        {
            var key = (ulong)e.Ticket.GetHashCode() ^ steam;
            if (!_paying.Add(key)) continue;
            _payingSteam[steam] = _payingSteam.GetValueOrDefault(steam) + 1;
            var ticket = e.Ticket;
            world.Give(player, e.RuneItem, e.Runes, given =>
            {
                _paying.Remove(key);
                _payingSteam[steam]--;
                if (!given || ledger.Find(ticket) is not { State: LedgerState.Owed } now) return;
                ledger.Paid(ticket);
                world.SaveLedger(ledger);
                world.Log($"salvage: player {player} got {now.Runes} owed runes for {now.Item}");
            });
        }
    }

    public int OwedRunes(EntityId player) => ledger.OwedTo(world.SteamIdOf(player)).Sum(e => e.Runes);

    /// <summary>The world stops: requests that did not start are dropped (the ledger keeps what did).</summary>
    public void Reset()
    {
        _batches.Clear();
        _current = null;
        _inFlight = false;
        _paying.Clear();
        _payingSteam.Clear();
    }
}
