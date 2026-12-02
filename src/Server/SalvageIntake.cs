// SPDX-License-Identifier: MIT
// World gear on its way to the salvage rules, each piece once, and only a piece the server can name exactly as world
// loot: salvage destroys items, so nothing is inferred. Gear comes three ways. Out of a chest or corpse
// (SalvageOrigin.Container): in the result of Auto Loot's own slot moves out of world loot (SalvageServer.MovedIn),
// which names each item entity and stamp, and from world loot a player opened or looted (their own E, Auto Loot's
// loot-all, a chest's screen), whose gear is noted item by item before it moves (SalvageHandTakes) and found again among
// what the player carries. A rule only ever marks such gear: a player may have put it in there, and salvage destroys
// items. The game's pickup notice names no item entity: it only makes the intake look now. With Kiln 0.2.0-dev.32.11 or
// newer, gear picked up loose from the ground: Kiln's items-received event (ReceivedEvents) says the game made that very
// item at the pickup. It is ground loot (SalvageOrigin.Ground) only when Kiln also says the game made the loose item it
// came from (LooseSource.Game; until Kiln's event says so every pickup is Unknown and marked at most, as is one from a
// loose item a mod spawned), and only while nothing else happens to that very item: any other arrival of it, a sighting
// in world loot or another player's hands, or a look at its player's inventories without it ends that for good
// (SalvageIdentities.NotGround), before anything else is asked, and a queued salvage asks again before its take
// (MaySalvage). Only ground loot could ever be salvaged by a rule, and only with automatic salvage on (AutoSalvage, off
// in 0.2.21: every rule marks). Gear a mod
// hands over (Loot Leveler's levelled copy of looted gear) is not ruled: its give does not say which looted piece it
// replaced. Every way in asks the items' history (SalvageIdentities, this session's, in memory) at its own moment of
// capture, so the marks stay sensible: an item someone was seen carrying before that is theirs, also when it comes back
// as the same item out of world loot it was put into (a sighting after real loot arrived never turns it away), and a
// followed piece seen in another player's hands is no longer followed (it changed hands). Every item comes in once: one
// that went through already, ruled or not, never comes back, and one that waited when its player left went through too.
// A piece that is gone before it settles (another mod swapped it for a copy; the player moved it away) is left to the
// player. SalvageServer's glue reads the events; this decides.
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

/// <summary>What the intake reads of the world: KilnSalvageWorld, a fake in the tests.</summary>
internal interface ISalvageReads
{
    /// <summary>The item as it is now in the player's inventories (backpack, action bar, worn); null when it is not there.</summary>
    SalvageItem? Read(EntityId player, EntityId itemEntity);

    /// <summary>Every gear item the player carries (backpack, action bar, worn and held), each by entity and stamp.</summary>
    IReadOnlyCollection<ItemKey> CarriedKeys(EntityId player);

    /// <summary>The gear in a container (world loot), each by entity and stamp.</summary>
    IReadOnlyList<ItemKey> GearKeysIn(EntityId container);

    /// <summary>Whether this very item (entity and stamp) still exists anywhere: false once it is destroyed or its id names
    /// another item; null when Kiln cannot tell.</summary>
    bool? Alive(ItemKey item);
}

internal sealed class SalvageIntake(ISalvageReads reads, SalvageSettle settle, SalvageHandTakes watch, Action<string> log)
{
    /// <summary>How many remembered items each sweep checks (every 500 ms).</summary>
    public const int SweepBudget = 64;

    private readonly SalvageIdentities _items = new();   // seen, ruled, through already: as long as each item lives

    /// <summary>The rules take the item now; false when they had it already (once per item).</summary>
    public bool Rule(ItemKey item) => _items.Rule(item);

    /// <summary>The item is gone for good (salvaged).</summary>
    public void Destroyed(ItemKey item) => _items.Gone(item);

    /// <summary>How many items are remembered (tests, diagnostics).</summary>
    public int Remembered => _items.Count;

    /// <summary>Forgets up to <see cref="SweepBudget"/> remembered items Kiln says are gone (SalvageServer's tick, every
    /// 500 ms).</summary>
    public int Sweep() => _items.Sweep(reads.Alive, SweepBudget);

    /// <summary>The item, only when the player carries this very one (the entity with this stamp).</summary>
    public SalvageItem? Exact(EntityId player, ItemKey item) =>
        reads.Read(player, item.Entity) is { } x && x.Key == item ? x : null;

    /// <summary>A player opened or looted world loot: its gear now, each piece by entity and stamp, is followed into the
    /// player's inventories. What the player carries now is never one, nor a piece anyone was seen carrying before (it
    /// was put in there: asked now, while it lies there, so a later sighting of the piece in the bag counts for nothing),
    /// and no watch, this player's or another's, follows such a piece any more; followed gear of an earlier source that
    /// arrived since the last look goes to the rules first.</summary>
    public void Source(EntityId player, EntityId host, string how)
    {
        var gear = reads.GearKeysIn(host);
        if (gear.Count == 0) return;   // a loose pickup, a plant: no gear in it
        foreach (var k in gear) _items.NotGround(k);   // ground loot put in there is chest gear now
        Look(player);
        var owned = gear.Where(_items.SeenCarried).ToHashSet();
        watch.Drop(owned);
        watch.Opened(player, host, gear.Where(k => !owned.Contains(k)), how);
        log($"salvage: player {player} {how} world loot {host} with {gear.Count} gear; following it" +
            (owned.Count > 0 ? $" except {owned.Count} carried before (the rules leave them)" : ""));
    }

    public bool Watching(EntityId player) => watch.Watching(player);

    /// <summary>The followed gear the player carries now goes to the rules (every 500 ms while a watch lasts, at once
    /// when a pickup notice comes, and before another source is followed).</summary>
    public void Look(EntityId player) => Arrived(player, reads.CarriedKeys(player));

    /// <summary>The player carries these now: followed gear among them arrived (to the rules); another player's watch
    /// lets go of each (it changed hands).</summary>
    private void Arrived(EntityId player, IEnumerable<ItemKey> carried)
    {
        foreach (var (key, how) in watch.Backpack(player, carried))
        {
            _items.NotGround(key);
            Admit(player, key, how, SalvageOrigin.Container);
        }
    }

    /// <summary>How far the items' history goes now (SalvageIdentities.Mark): Auto Loot's loop takes it as it sends a
    /// move (GearMove.Before).</summary>
    public ulong Mark => _items.Mark;

    /// <summary>One piece of gear an Auto Loot slot move brought out of a chest or corpse, as its result names it (a rule
    /// marks it at most). Taken only while the player carries that very item; when it is gone already (another mod
    /// swapped it as it landed), nothing. Never a piece anyone was seen carrying before the loop sent the move (it was put
    /// into that world loot): asked with the history's mark at the send, so a sighting the move itself brought (its own
    /// items-received event, a note after it ran, in whatever step Kiln ran it) counts for nothing.</summary>
    public void Moved(GearMove move, MovedGear gear, string how)
    {
        _items.NotGround(gear.Key);   // out of a chest or corpse: whatever it was before, chest gear now
        if (_items.SeenBy(gear.Key, move.Before ?? ulong.MaxValue))
        {
            log($"salvage: player {move.Player}'s gear {gear.Entity} ({how}) was carried before; the rules leave it");
            return;
        }
        Admit(move.Player, gear.Key, how, SalvageOrigin.Container);
    }

    /// <summary>What the player carries in this sim step, noted as the items' history (SalvageServer's tick, every
    /// 500 ms); followed gear among it arrived.</summary>
    public void Note(EntityId player, ulong step)
    {
        var carried = reads.CarriedKeys(player);
        // ground loot of this player's that is not in their inventories now left them (into a chest, another player):
        // whatever comes back of it is no ground loot; and one in this player's hands that was another's changed hands
        foreach (var k in _items.GroundBy(player))
            if (!carried.Contains(k)) _items.NotGround(k);
        foreach (var k in carried)
            if (_items.GroundOf(k) is { } by && by != player) _items.NotGround(k);
        _items.Saw(carried, step);
        Arrived(player, carried);
    }

    /// <summary>Kiln's items-received event named this piece entering <paramref name="player"/>'s inventories in sim step
    /// <paramref name="step"/>, whatever brought it. <paramref name="pickup"/>: how the rules take it as a piece picked up
    /// loose from the ground (ReceivedEvents.How, while the player's rules run); null for any other arrival.
    /// <paramref name="source"/>: who made the loose item it came from. Any arrival but the pickup that made the piece ends
    /// its ground eligibility, before anything else is asked; from then on it is in the history as carried, and followed
    /// gear arrived now.</summary>
    public void Receive(EntityId player, ItemKey item, ulong step, string? pickup, LooseSource source)
    {
        if (item.Entity.IsNone || item.Stamp == 0) return;
        if (pickup is null || !Pickup(player, item, step, pickup, source)) _items.NotGround(item);
        _items.Entered(item, step);
        Arrived(player, [item]);
    }

    /// <summary>A piece picked up loose from the ground in sim step <paramref name="step"/>: the game made it at that pickup;
    /// ground loot when Kiln says the game made the loose item too (<paramref name="source"/> Game). Never one anyone was
    /// seen carrying in that step or before (a fresh item cannot have been: if Kiln ever said otherwise, the rules leave
    /// it), nor one that lost its ground eligibility once. From a loose item a mod spawned, or one nothing names the maker
    /// of, it is marked at most. True: it is ground loot.</summary>
    private bool Pickup(EntityId player, ItemKey item, ulong step, string how, LooseSource source)
    {
        if (_items.HeldBefore(item, step))
        {
            log($"salvage: player {player}'s gear {item.Entity} ({how}) was carried before; the rules leave it");
            return false;
        }
        if (source != LooseSource.Game)
        {
            // a mod's loose item, or one nothing names the maker of (every pickup until Kiln's event says): marked at most
            if (source == LooseSource.Mod)
                log($"salvage: player {player}'s gear {item.Entity} ({how}) came from a loose item a mod spawned; the rules mark it at most");
            Admit(player, item, how, SalvageOrigin.Container);
            return false;
        }
        if (!_items.Ground(player: player, item: item)) return false;
        Admit(player, item, how, SalvageOrigin.Ground);
        return true;
    }

    /// <summary>A rule may still salvage this very item for <paramref name="player"/>: it is ground loot of their pickup
    /// and nothing else happened to it (asked again by a queued salvage before its take).</summary>
    public bool MaySalvage(EntityId player, ItemKey item) => _items.IsGround(item, player);

    /// <summary>World gear for the rules once it settled (another mod may still change it): only while the player
    /// carries that very item, and never one that went through already (ruled, or consumed when it settled or left), nor
    /// one that waits already (one that came out of a chest or corpse either way stays mark-only).</summary>
    private void Admit(EntityId player, ItemKey key, string how, SalvageOrigin origin)
    {
        if (_items.IsDone(key)) return;
        if (Exact(player, key) is not null) settle.Arrived(player, key, how, origin);
    }

    /// <summary>The gear that settled, for the rules: each as it is now, with how it arrived and where it came from. Each
    /// piece goes through once, whatever the rules then do; one the player no longer carries is left to them.</summary>
    public IReadOnlyList<(EntityId Player, SalvageItem Item, string How, SalvageOrigin Origin)> Settled()
    {
        var list = new List<(EntityId, SalvageItem, string, SalvageOrigin)>();
        foreach (var player in settle.Players)
            foreach (var d in settle.Poll(player, reads.CarriedKeys(player)))
            {
                if (_items.IsDone(d.Item)) continue;
                _items.Consumed(d.Item);
                if (d.Left || Exact(player, d.Item) is not { } item)
                {
                    log($"salvage: player {player}'s new world gear {d.Item.Entity} ({d.How}) left before it settled " +
                        "(another mod may have replaced it); the rules leave it");
                    continue;
                }
                // ground loot only while it still is: one that went through a chest or another player meanwhile is chest gear
                var origin = d.Origin == SalvageOrigin.Ground && _items.IsGround(d.Item, player) ? SalvageOrigin.Ground : SalvageOrigin.Container;
                list.Add((player, item, d.How, origin));
            }
        return list;
    }

    /// <summary>A player left: what waits for them is dropped, and each piece that waited went through the intake (it
    /// may lie in a chest when they come back: it never comes in again). What is remembered of their items stays while
    /// the items exist (it is history of the items, not of the visit).</summary>
    public void Forget(EntityId player)
    {
        foreach (var item in _items.GroundBy(player)) _items.NotGround(item);
        foreach (var item in settle.Forget(player)) _items.Consumed(item);
        watch.Forget(player);
    }
}
