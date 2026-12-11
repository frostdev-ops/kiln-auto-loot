// SPDX-License-Identifier: MIT
// Salvage requests, one item at a time: check it again, see that its runes fit, write the ledger entry and the item's
// ticket, take the item (the game destroys gear), give the runes. Whether salvage still runs is asked again as each item
// starts and right before its take (the fit check answers later): when it stopped, the request ends and nothing is taken.
// Each item is followed as the one particular item (entity and stamp) its request named, from its first read to its take
// (the player's request names the items their window showed: SalvageTokens): after the fit check it is read again, and a different item on that id, a new protection (kept, a gem, worn, quest) or another place or
// yield refuses the take. From then until the take answers the item is being taken (Taking, the in-flight window: Kiln
// runs the take when it gets to it, later behind a backlog, and checks the slot and entity, not Keep), so SalvageServer
// refuses marks and Keep on it in that window. A gem socketed in that window is caught by Kiln's checked take
// (CheckedTakes, Kiln 0.2.0-dev.32.11), which reads the gem slot inside the take itself and takes nothing then; Kiln's
// plain take does not look at it. A request a player makes (their Salvage tab) takes with the checked take where Kiln
// has it, else with the plain take as in 0.2.20. A rule's request (Auto) runs only with automatic salvage on (AutoSalvage,
// off in 0.2.21: such a request takes nothing, and none is made), only by a checked take, and each of its items only
// while it is still one a rule may salvage (its predicate, asked as the item starts and again right before its take).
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
    /// <summary>The take that destroys the item. <paramref name="checkedOnly"/>: only Kiln's checked take may run it
    /// (a rule's request); without one it is no take.</summary>
    void Take(SalvageItem item, bool checkedOnly, Action<bool> done);
    void Give(EntityId holder, uint item, int count, Action<bool> done);
    void SaveLedger(SalvageLedger ledger);
    void Log(string line);
}

/// <param name="ready">Salvage runs right now (SalvageServer.Ready, read live); null: always.</param>
/// <param name="destroyed">An item was taken (destroyed) for its runes.</param>
/// <param name="autoSalvage">Automatic salvage runs (AutoSalvage.On): a rule's request may take anything. Off: a rule's
/// request ends untouched, and only a request the player makes destroys gear.</param>
internal sealed class SalvageJobs(ISalvageWorld world, SalvageLedger ledger, Func<bool>? ready = null, Action<SalvageItem>? destroyed = null,
    bool autoSalvage = false)
{
    /// <summary>One item of a request: the very item it named (entity and stamp). Another item on that id is never taken.</summary>
    private readonly record struct Wanted(EntityId Entity, ulong Stamp);

    /// <param name="auto">A rule's request: checked takes only, and each item only while <paramref name="still"/> says a
    /// rule may still salvage it.</param>
    private sealed class Batch(EntityId player, Queue<Wanted> items, Action<SalvageOutcome>? done, bool auto, Func<ItemKey, bool>? still)
    {
        public EntityId Player { get; } = player;
        public Queue<Wanted> Items { get; } = items;
        public Action<SalvageOutcome>? Done { get; } = done;
        public bool Auto { get; } = auto;
        public Func<ItemKey, bool>? Still { get; } = still;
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
    private readonly HashSet<ulong> _paying = [];
    private readonly Dictionary<ulong, int> _payingSteam = new();

    public SalvageLedger Ledger => ledger;

    /// <summary>A request is running or waiting for this player.</summary>
    public bool Busy(EntityId player) => _current?.Player == player || _batches.Any(b => b.Player == player);

    /// <summary>This item's take is out right now (checked a last time, not answered yet): its marks and Keep must wait.</summary>
    public bool Taking(EntityId itemEntity) => _taking is { } k && !itemEntity.IsNone && k.Entity == itemEntity;

    /// <summary>The player's request (their Salvage tab): these very items (entity and stamp, SalvageTokens), each
    /// taken only while it is still that item.</summary>
    public void Enqueue(EntityId player, IEnumerable<ItemKey> items, Action<SalvageOutcome>? done) =>
        Add(new Batch(player, new Queue<Wanted>(items.Distinct().Select(k => new Wanted(k.Entity, k.Stamp))), done, false, null));

    /// <summary>A rule's request: these very items (entity and stamp), taken only by Kiln's checked take, and each only
    /// while <paramref name="still"/> (null: always) says a rule may still salvage it, asked as it starts and right
    /// before its take.</summary>
    public void EnqueueRule(EntityId player, IEnumerable<ItemKey> items, Action<SalvageOutcome>? done, Func<ItemKey, bool>? still = null) =>
        Add(new Batch(player, new Queue<Wanted>(items.Distinct().Select(k => new Wanted(k.Entity, k.Stamp))), done, true, still));

    private void Add(Batch batch)
    {
        _batches.Enqueue(batch);
        Pump();
    }

    /// <summary>A rule's item that is no longer one a rule may salvage (it went through a chest or another player's
    /// hands since the rule ruled): skipped, never taken.</summary>
    private bool NoLonger(Batch b, ItemKey item)
    {
        if (b.Still is not { } still || still(item)) return false;
        b.Skip(SalvageBlock.Changed);
        world.Log($"salvage: player {b.Player}'s gear {item.Entity} is no longer ground loot a rule may salvage; it is not taken");
        return true;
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
        if (Stopped(b)) return;
        if (b.Auto && !autoSalvage)
        {
            // no rule destroys gear by itself: only the player's own salvage does
            b.Skip(SalvageBlock.Stopped);
            while (b.Items.TryDequeue(out _)) b.Skip(SalvageBlock.Stopped);
            world.Log($"salvage: automatic salvage is off: player {b.Player}'s gear {wanted.Entity} is not taken by a rule");
            return;
        }
        if (NoLonger(b, new ItemKey(wanted.Entity, wanted.Stamp))) return;
        // only the player's own backpack is read: another player's item, a container's or an id they never had is no item
        if (world.Read(b.Player, wanted.Entity) is not { } item || item.Stamp != wanted.Stamp)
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
                // no room for this one's runes: this item stays and the next one is still tried (its runes may be fewer
                // and still top up the carried rune stack; each item asks the game again)
                b.Skip(SalvageBlock.NoRoom);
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
        if (NoLonger(b, item.Key))   // asked again right before the ledger entry and the take, in the same tick as both
        {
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
        world.Take(item, b.Auto, taken =>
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
