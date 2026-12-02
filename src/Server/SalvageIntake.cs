// SPDX-License-Identifier: MIT
// World gear on its way to the salvage rules, each piece once, and only a piece the server can name exactly as world
// loot: salvage destroys items, so nothing is inferred. Gear comes two ways: in the result of Auto Loot's own slot moves
// out of world loot (SalvageServer.MovedIn), which names each item entity and stamp, and from world loot a player opened
// or looted (their own E, Auto Loot's loot-all, a chest's screen), whose gear is noted item by item before it moves
// (SalvageHandTakes) and found again among what the player carries. The game's pickup notice names no item entity: it
// only makes the intake look now. With Kiln 0.2.0-dev.32.11 or newer a third way names the item too: Kiln's
// items-received event (ReceivedEvents), for gear picked up loose from the ground and for Loot Leveler's levelled copy of
// looted gear; an item the player was seen carrying in an earlier step is never one (SalvageSightings). A piece that is
// gone before it settles (another mod swapped it for a copy; the player moved it away) is left to the player; the copy
// meets the rules only through its own event. SalvageServer's glue reads the events; this decides.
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
}

internal sealed class SalvageIntake(ISalvageReads reads, SalvageSettle settle, SalvageHandTakes watch, Action<string> log)
{
    private readonly HashSet<ItemKey> _ruled = [];   // the items the rules already handled this world (entity and stamp)
    private readonly SalvageSightings _seen = new();   // what each player carried, by step (the items-received check)

    /// <summary>The rules take the item now; false when they had it already (once per item).</summary>
    public bool Rule(ItemKey item) => _ruled.Add(item);

    /// <summary>The item, only when the player carries this very one (the entity with this stamp).</summary>
    public SalvageItem? Exact(EntityId player, ItemKey item) =>
        reads.Read(player, item.Entity) is { } x && x.Key == item ? x : null;

    /// <summary>A player opened or looted world loot: its gear now, each piece by entity and stamp, is followed into the
    /// player's inventories. What the player carries now is never one.</summary>
    public void Source(EntityId player, EntityId host, string how)
    {
        var gear = reads.GearKeysIn(host);
        if (gear.Count == 0) return;   // a loose pickup, a plant: no gear in it
        watch.Backpack(player, reads.CarriedKeys(player));
        watch.Opened(player, host, gear, how);
        log($"salvage: player {player} {how} world loot {host} with {gear.Count} gear; following it");
    }

    public bool Watching(EntityId player) => watch.Watching(player);

    /// <summary>The followed gear the player carries now goes to the rules (every 500 ms while a watch lasts, and at once
    /// when a pickup notice comes).</summary>
    public void Look(EntityId player)
    {
        foreach (var (key, how) in watch.Backpack(player, reads.CarriedKeys(player)))
            if (Exact(player, key) is { } item) Fresh(player, item, how);
    }

    /// <summary>One piece of gear an Auto Loot slot move brought, as its result names it. Taken only while the player
    /// carries that very item; when it is gone already (another mod swapped it as it landed), nothing.</summary>
    public void Moved(GearMove move, MovedGear gear, string how)
    {
        if (Exact(move.Player, gear.Key) is { } item) Fresh(move.Player, item, how);
    }

    /// <summary>What the player carries in this sim step, noted for <see cref="Received"/> (SalvageServer's tick, every
    /// 500 ms while the items-received event runs).</summary>
    public void Note(EntityId player, ulong step) => _seen.Saw(player, reads.CarriedKeys(player), step);

    /// <summary>Kiln's items-received event named this piece arriving in the player's inventories in sim step
    /// <paramref name="step"/>: picked up loose from the ground, or a levelled copy Loot Leveler handed over. Taken only
    /// while the player carries that very item, and never one they were seen carrying in an earlier step (their own: it
    /// left and came back). A piece the rules had, or one that waits already (its move result named it too), is not added
    /// again.</summary>
    public void Received(EntityId player, ItemKey item, ulong step, string how)
    {
        if (_seen.HeldBefore(player, item, step))
        {
            log($"salvage: player {player}'s gear {item.Entity} ({how}) was theirs before; the rules leave it");
            return;
        }
        if (Exact(player, item) is { } x) Fresh(player, x, how);
    }

    /// <summary>World gear for the rules once it settled (another mod may still change it). A piece the rules had, or
    /// one that waits already, is not added again.</summary>
    public void Fresh(EntityId player, SalvageItem item, string how)
    {
        if (!_ruled.Contains(item.Key)) settle.Arrived(player, item.Key, how);
    }

    /// <summary>The gear that settled, for the rules: each as it is now, with how it arrived. A piece the rules had
    /// already is left out; one the player no longer carries is left to them.</summary>
    public IReadOnlyList<(EntityId Player, SalvageItem Item, string How)> Settled()
    {
        var list = new List<(EntityId, SalvageItem, string)>();
        foreach (var player in settle.Players)
            foreach (var d in settle.Poll(player, reads.CarriedKeys(player)))
            {
                if (_ruled.Contains(d.Item)) continue;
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

    public void Forget(EntityId player)
    {
        settle.Forget(player);
        watch.Forget(player);
        _seen.Forget(player);
    }
}
