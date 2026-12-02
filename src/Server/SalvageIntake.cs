// SPDX-License-Identifier: MIT
// World gear on its way to the salvage rules, each piece once, and only a piece the server can name exactly as world
// loot: salvage destroys items, so nothing is inferred. Gear comes two ways: in the result of Auto Loot's own slot moves
// out of world loot (SalvageServer.MovedIn), which names each item entity and stamp, and from world loot a player opened
// or looted (their own E, Auto Loot's loot-all, a chest's screen), whose gear is noted item by item before it moves
// (SalvageHandTakes) and found again among what the player carries. The game's pickup notice names no item entity: it
// only makes the intake look now. With Kiln 0.2.0-dev.32.11 or newer a third way names the item too: Kiln's
// items-received event (ReceivedEvents), for gear picked up loose from the ground; an item anyone was seen carrying in
// that step or before is never one. Gear a mod hands over (Loot Leveler's levelled copy of looted gear) is not ruled:
// its give does not say which looted piece it replaced. Every way in asks the items' history (SalvageIdentities) at its
// own moment of capture: an item someone was seen carrying before that is theirs, also when it comes back as the same
// item out of world loot it was put into (a sighting after real loot arrived never turns it away). An item dropped and
// picked up again is another item (the game makes it anew), so it has no history and comes in as a pickup. Every item
// comes in once: one that went through already, ruled or not, never comes back, and one that waited when its player
// left went through too. A piece that is gone before it settles (another mod swapped it for a copy; the player moved
// it away) is left to the player. SalvageServer's glue reads the events; this decides.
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

    /// <summary>Forgets up to <see cref="SweepBudget"/> remembered items Kiln says are gone (SalvageServer's tick).</summary>
    public int Sweep() => _items.Sweep(reads.Alive, SweepBudget);

    /// <summary>The item, only when the player carries this very one (the entity with this stamp).</summary>
    public SalvageItem? Exact(EntityId player, ItemKey item) =>
        reads.Read(player, item.Entity) is { } x && x.Key == item ? x : null;

    /// <summary>A player opened or looted world loot: its gear now, each piece by entity and stamp, is followed into the
    /// player's inventories. What the player carries now is never one, nor a piece anyone was seen carrying before (it
    /// was put in there: asked now, while it lies there, so a later sighting of the piece in the bag counts for nothing);
    /// followed gear of an earlier source that arrived since the last look goes to the rules first.</summary>
    public void Source(EntityId player, EntityId host, string how)
    {
        var gear = reads.GearKeysIn(host);
        if (gear.Count == 0) return;   // a loose pickup, a plant: no gear in it
        Look(player);
        var owned = gear.Where(_items.SeenCarried).ToHashSet();
        watch.Opened(player, host, gear.Where(k => !owned.Contains(k)), how);
        log($"salvage: player {player} {how} world loot {host} with {gear.Count} gear; following it" +
            (owned.Count > 0 ? $" except {owned.Count} carried before (the rules leave them)" : ""));
    }

    public bool Watching(EntityId player) => watch.Watching(player);

    /// <summary>The followed gear the player carries now goes to the rules (every 500 ms while a watch lasts, at once
    /// when a pickup notice comes, and before another source is followed).</summary>
    public void Look(EntityId player)
    {
        foreach (var (key, how) in watch.Backpack(player, reads.CarriedKeys(player))) Admit(player, key, how);
    }

    /// <summary>One piece of gear an Auto Loot slot move brought, as its result names it. Taken only while the player
    /// carries that very item; when it is gone already (another mod swapped it as it landed), nothing. Never a piece
    /// anyone was seen carrying in the step the move was sent or before (it was put into that world loot): Kiln runs the
    /// move in the next step, so a sighting of the piece once it arrived counts for nothing.</summary>
    public void Moved(GearMove move, MovedGear gear, string how)
    {
        if (_items.HeldBefore(gear.Key, move.Sent ?? ulong.MaxValue))
        {
            log($"salvage: player {move.Player}'s gear {gear.Entity} ({how}) was carried before; the rules leave it");
            return;
        }
        Admit(move.Player, gear.Key, how);
    }

    /// <summary>What the player carries in this sim step, noted as the items' history (SalvageServer's tick, every
    /// 500 ms).</summary>
    public void Note(EntityId player, ulong step) => _items.Saw(reads.CarriedKeys(player), step);

    /// <summary>Kiln's items-received event named this piece entering a player's inventories in sim step
    /// <paramref name="step"/>, whatever brought it: from then on it is in the history as carried (after
    /// <see cref="Received"/> asked about it).</summary>
    public void Carried(ItemKey item, ulong step)
    {
        if (!item.Entity.IsNone && item.Stamp != 0) _items.Entered(item, step);
    }

    /// <summary>Kiln's items-received event named this piece picked up loose from the ground in sim step
    /// <paramref name="step"/>. Never one anyone was seen carrying in that step or before (theirs: it left and came back).</summary>
    public void Received(EntityId player, ItemKey item, ulong step, string how)
    {
        if (_items.HeldBefore(item, step))
        {
            log($"salvage: player {player}'s gear {item.Entity} ({how}) was carried before; the rules leave it");
            return;
        }
        Admit(player, item, how);
    }

    /// <summary>World gear for the rules once it settled (another mod may still change it): only while the player
    /// carries that very item, and never one that went through already (ruled, or consumed when it settled or left), nor
    /// one that waits already.</summary>
    private void Admit(EntityId player, ItemKey key, string how)
    {
        if (_items.IsDone(key)) return;
        if (Exact(player, key) is not null) settle.Arrived(player, key, how);
    }

    /// <summary>The gear that settled, for the rules: each as it is now, with how it arrived. Each piece goes through once,
    /// whatever the rules then do; one the player no longer carries is left to them.</summary>
    public IReadOnlyList<(EntityId Player, SalvageItem Item, string How)> Settled()
    {
        var list = new List<(EntityId, SalvageItem, string)>();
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
                list.Add((player, item, d.How));
            }
        return list;
    }

    /// <summary>A player left: what waits for them is dropped, and each piece that waited went through the intake (it
    /// may lie in a chest when they come back: it never comes in again). What is remembered of their items stays while
    /// the items exist (it is history of the items, not of the visit).</summary>
    public void Forget(EntityId player)
    {
        foreach (var item in settle.Forget(player)) _items.Consumed(item);
        watch.Forget(player);
    }
}
