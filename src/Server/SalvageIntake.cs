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
    private readonly HashSet<EntityId> _ruled = [];   // item entities the rules already handled this world

    /// <summary>The rules had this item already.</summary>
    public bool Ruled(EntityId item) => _ruled.Contains(item);

    /// <summary>The rules take the item now; false when they had it already (once per item).</summary>
    public bool Rule(EntityId item) => _ruled.Add(item);

    /// <summary>The gear a pickup notice of <paramref name="picked"/> brought, read in the slot it landed in: the piece
    /// itself, or the copy another mod already put there (Loot Leveler's next tier: the same kind of gear, which the rules
    /// did not have yet). Null when the slot holds no gear, or gear that is not this pickup.</summary>
    public SalvageItem? Landed(EntityId player, uint picked, ulong slot)
    {
        if (reads.AtSlot(player, slot) is not { } item) return null;
        if (item.Item == picked) return item;
        if (_ruled.Contains(item.ItemEntity) || !reads.IsGear(item.Item) || reads.KindOf(item.Item) != reads.KindOf(picked)) return null;
        if (!settle.Waiting(player, item.ItemEntity))   // said once, when the notice and the ledger both find the copy
            log($"salvage: the slot of player {player}'s pickup {picked} holds {item.Name} now: another mod replaced it; the rules take the new item");
        return item;
    }

    /// <summary>One piece of gear an Auto Loot slot move brought (its ledger). Read by its item entity; when that is gone
    /// already, either the pickup notice of the same move brought it before (it waits to settle, and the settle finds what
    /// replaced it), or the slot it landed in is read again: another mod swapped it there first.</summary>
    public void Moved(EntityId player, MovedGear gear, string how)
    {
        if (reads.Read(player, gear.Entity) is { } item)
        {
            Fresh(player, item, how);
            return;
        }
        if (settle.Waiting(player, gear.Entity)) return;
        if (Landed(player, gear.Item, gear.Slot) is { } copy) Fresh(player, copy, how);
    }

    /// <summary>World gear for the rules, once it settled (SalvageSettle: another mod may still swap it for a copy). A
    /// piece the rules had, or one that waits already, is not added again.</summary>
    public void Fresh(EntityId player, SalvageItem item, string how)
    {
        if (_ruled.Contains(item.ItemEntity)) return;
        settle.Arrived(player, item.ItemEntity, reads.KindOf(item.Item), item.Rarity, how, reads.CarriedEntities(player));
    }

    /// <summary>The gear that settled, for the rules: each as it is now, with how it arrived. A piece the rules had
    /// already is left out (the same gear brought both ways, or its copy found a second time).</summary>
    public IReadOnlyList<(EntityId Player, SalvageItem Item, string How)> Settled()
    {
        var list = new List<(EntityId, SalvageItem, string)>();
        foreach (var player in settle.Players)
        {
            var carried = reads.CarriedEntities(player);
            var due = settle.Poll(player, carried, e => reads.Read(player, e) is { } x ? (reads.KindOf(x.Item), x.Rarity) : null);
            foreach (var d in due)
            {
                if (_ruled.Contains(d.Item) || reads.Read(player, d.Item) is not { } item) continue;
                if (d.Replaced)
                    log($"salvage: player {player}'s new world gear was replaced by {item.Name} (another mod, e.g. Loot Leveler); the rules take the new item");
                list.Add((player, item, d.Replaced ? d.How + ", replaced" : d.How));
            }
        }
        return list;
    }
}
