// SPDX-License-Identifier: MIT
// World gear on its way to the salvage rules, each piece once. SalvageServer's glue reads the events; this decides. Gear
// comes two ways: with the game's pickup notice (SalvageServer.Arrived: a loot-all, a hand take, a walk-over pickup) and
// in the ledger of Auto Loot's own slot moves (SalvageServer.MovedIn). Since 0.2.21 those moves carry the pickup notice
// too where Kiln has moves like a pickup (0.2.0-dev.32.11 or newer), so one piece can come both ways; and a mod that
// reacts to the notice (Loot Leveler swaps looted gear for a copy at the player's level) may already have replaced it in
// the slot it landed in by the time either is read. The rules see a piece, or its copy, once.
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

/// <summary>What the intake reads of the world: KilnSalvageWorld, a fake in the tests.</summary>
internal interface ISalvageReads
{
    /// <summary>The item as it is now in the player's backpack or action bar; null when it is not there.</summary>
    SalvageItem? Read(EntityId player, EntityId itemEntity);

    /// <summary>The gear in one of the player's slots (Kiln's SlotId value); null when it holds none.</summary>
    SalvageItem? AtSlot(EntityId player, ulong slot);

    /// <summary>Every gear item entity the player carries (backpack and action bar).</summary>
    IReadOnlyList<EntityId> CarriedEntities(EntityId player);

    /// <summary>The kind a rule names for an item (by its EquipmentSlotType).</summary>
    SalvageKind KindOf(uint item);

    /// <summary>The item is gear (GearRules.IsGear of its row).</summary>
    bool IsGear(uint item);
}

internal sealed class SalvageIntake(ISalvageReads reads, SalvageSettle settle, Action<string> log)
{
    private readonly HashSet<ItemKey> _ruled = [];   // the items the rules already handled this world (entity and stamp)

    /// <summary>The rules had this item already. By its stamp too: the game hands a freed item entity id to a new item,
    /// which the rules have not seen.</summary>
    public bool Ruled(ItemKey item) => _ruled.Contains(item);

    /// <summary>The rules take the item now; false when they had it already (once per item).</summary>
    public bool Rule(ItemKey item) => _ruled.Add(item);

    /// <summary>The gear a pickup notice of <paramref name="picked"/> brought, read in the slot it landed in: the piece
    /// itself, or the copy another mod already put there (Loot Leveler's next tier: the same kind of gear, which the rules
    /// did not have yet). Null when the slot holds no gear, or gear that is not this pickup.</summary>
    public SalvageItem? Landed(EntityId player, uint picked, ulong slot)
    {
        if (reads.AtSlot(player, slot) is not { } item) return null;
        if (item.Item == picked) return item;
        if (_ruled.Contains(item.Key) || !reads.IsGear(item.Item) || reads.KindOf(item.Item) != reads.KindOf(picked)) return null;
        if (!settle.Waiting(player, item.ItemEntity))   // said once, when the notice and the ledger both find the copy
            log($"salvage: the slot of player {player}'s pickup {picked} holds {item.Name} now: another mod replaced it; the rules take the new item");
        return item;
    }

    /// <summary>One piece of gear an Auto Loot slot move brought (its ledger). Read by its item entity (and stamp). When
    /// it is gone already: nothing when the rules had it, the player threw it away, or the pickup notice of the same move
    /// brought it before (it waits to settle, and the settle finds what replaced it). Otherwise the slot it landed in is
    /// read again, as another mod may have swapped it there first; what is there is its copy only when the player did not
    /// carry it before the move (their own gear never is), the rules have not had it, nothing else explains it, and it is
    /// gear of the same kind and rarity.</summary>
    public void Moved(GearMove move, MovedGear gear, string how)
    {
        var player = move.Player;
        if (reads.Read(player, gear.Entity) is { } item && (gear.Stamp == 0 || item.Stamp == 0 || item.Stamp == gear.Stamp))
        {
            Fresh(player, item, how);
            return;
        }
        if (_ruled.Contains(gear.Key) || settle.Gone(gear.Entity) || settle.Waiting(player, gear.Entity)) return;
        if (move.Before is not { } before) return;   // what the player had is not known: no copy can be told from it
        if (reads.AtSlot(player, gear.Slot) is not { } copy || before.Contains(copy.Key) || _ruled.Contains(copy.Key) ||
            settle.IsExplained(copy.ItemEntity) || settle.Waiting(player, copy.ItemEntity)) return;
        if (!reads.IsGear(copy.Item) || reads.KindOf(copy.Item) != reads.KindOf(gear.Item) || move.Rarity >= 0 && copy.Rarity != move.Rarity) return;
        log($"salvage: the slot of player {player}'s auto loot {gear.Item} holds {copy.Name} now: another mod replaced it; the rules take the new item");
        Fresh(player, copy, how + ", replaced");
    }

    /// <summary>World gear for the rules, once it settled (SalvageSettle: another mod may still swap it for a copy). A
    /// piece the rules had, or one that waits already, is not added again; the copy of one that waits joins it
    /// (SalvageSettle.Arrived).</summary>
    public void Fresh(EntityId player, SalvageItem item, string how)
    {
        if (_ruled.Contains(item.Key)) return;
        settle.Arrived(player, item.ItemEntity, reads.KindOf(item.Item), item.Rarity, how, reads.CarriedEntities(player), item.Slot);
    }

    /// <summary>The gear that settled, for the rules: each as it is now, with how it arrived. A piece the rules had
    /// already is left out (the same gear brought both ways, or its copy found a second time), and is never taken for the
    /// replacement of another.</summary>
    public IReadOnlyList<(EntityId Player, SalvageItem Item, string How)> Settled()
    {
        var list = new List<(EntityId, SalvageItem, string)>();
        foreach (var player in settle.Players)
        {
            var carried = reads.CarriedEntities(player);
            var due = settle.Poll(player, carried,
                e => reads.Read(player, e) is { } x && !_ruled.Contains(x.Key) ? (reads.KindOf(x.Item), x.Rarity) : null);
            foreach (var d in due)
            {
                if (reads.Read(player, d.Item) is not { } item || _ruled.Contains(item.Key)) continue;
                if (d.Replaced)
                    log($"salvage: player {player}'s new world gear was replaced by {item.Name} (another mod, e.g. Loot Leveler); the rules take the new item");
                list.Add((player, item, d.Replaced ? d.How + ", replaced" : d.How));
            }
        }
        return list;
    }
}
