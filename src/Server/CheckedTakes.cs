// SPDX-License-Identifier: MIT
// Kiln's checked take (Items.TakeChecked, Kiln 0.2.0-dev.32.11): the take that salvage destroys gear with, which reads the
// item's gem slot again inside the take's own transaction, right before the removal, and checks the item entity's stamp.
// A gem in it by then (socketed after the last read) is GemSocketed, another item or stamp SlotChanged, a gem slot
// kiln.items cannot read Refused: in each case nothing is taken. Only Done took the item. Kiln's plain take (TakeSlot)
// checks the slot and item entity only, so a gem socketed between the last read and the step the take ran in went with
// the item. Neither looks at the item's history (where it was since it was last read), so a rule never destroys gear by
// itself in 0.2.21 (AutoSalvage): the take serves the salvage a player starts.
//
// Written for the 0.2.0-dev.31.35 SDK, which has neither Items.TakeChecked nor Items.CheckedTakesAvailable, so both are
// bound once by reflection (the shape checked). On an older Kiln they are not there (Installed false): a salvage a player
// starts takes as in 0.2.20. Since 0.2.31 the mod builds on Kiln 0.2.0-dev.32.24 and needs it, so both always bind
// there (the offline tests check it against 32.24); the binding stays as it was reviewed.
using System.Reflection;
using Kiln;

namespace KilnAutoLoot.Server;

internal static class CheckedTakes
{
    /// <summary>The Kiln that ships the checked take.</summary>
    internal const string KilnVersion = "0.2.0-dev.32.11";

    /// <summary>ItemsStatus.GemSocketed (11; not in the 31.35 SDK this was written for): a gem was in the item's gem slot.</summary>
    internal const ItemsStatus GemSocketed = (ItemsStatus)11;

    /// <summary>Items.CheckedTakesAvailable and Items.TakeChecked, with 32.11's shape.</summary>
    internal sealed class Binding(Func<bool> available, Func<EntityId, InventorySlot, bool, Task<ItemsResult>> take)
    {
        /// <summary>Items.CheckedTakesAvailable (Kiln's own live answer).</summary>
        public Func<bool> Available { get; } = available;

        /// <summary>Items.TakeChecked(target, slot, dryRun).</summary>
        public Func<EntityId, InventorySlot, bool, Task<ItemsResult>> Take { get; } = take;
    }

    private static readonly Binding? Bound = Bind(typeof(Items));

    /// <summary>The checked take on <paramref name="items"/> (Kiln's <see cref="Items"/>): both members with 32.11's shape,
    /// or null.</summary>
    internal static Binding? Bind(Type items)
    {
        try
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
            var available = items.GetProperty("CheckedTakesAvailable", flags)?.GetMethod;
            var take = items.GetMethod("TakeChecked", flags, [typeof(EntityId), typeof(InventorySlot), typeof(bool)]);
            if (available is null || available.ReturnType != typeof(bool) || take is null ||
                take.ReturnType != typeof(Task<ItemsResult>))
                return null;
            return new Binding(available.CreateDelegate<Func<bool>>(),
                take.CreateDelegate<Func<EntityId, InventorySlot, bool, Task<ItemsResult>>>());
        }
        catch (Exception e) when (e is ArgumentException or AmbiguousMatchException or MissingMethodException)
        {
            return null;
        }
    }

    /// <summary>This host's Kiln has the checked take (<see cref="KilnVersion"/> or newer), whether or not it runs.</summary>
    internal static bool Installed => Bound is not null;

    /// <summary>The checked take works here right now (Kiln's own answer, read live; false on an older Kiln).</summary>
    internal static bool Available => Ready(Bound);

    internal static bool Ready(Binding? b)
    {
        try { return b?.Available() == true; }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { return false; }
    }

    /// <summary>Kiln's checked take of <paramref name="slot"/> (Available only).</summary>
    internal static Task<ItemsResult> Take(EntityId holder, InventorySlot slot) =>
        (Bound ?? throw new InvalidOperationException($"no checked take (needs Kiln {KilnVersion} or newer)")).Take(holder, slot, false);

    /// <summary>A take's status as kiln.log says it (GemSocketed has no name in the older SDK).</summary>
    internal static string Name(ItemsStatus status) => status == GemSocketed ? "GemSocketed" : status.ToString();

    /// <summary>kiln.log's line at a world's start: how salvage takes gear here.</summary>
    internal static string Line(bool installed, bool available) => available
        ? "salvage takes: checked (Items.TakeChecked): Kiln reads the gem slot inside the take, so an item with a gem in " +
          "it is never taken"
        : $"salvage takes: plain ({(installed ? "Kiln says checked takes do not run here" : $"Kiln {KilnVersion} or newer has them")}): " +
          "a salvage a player starts takes as in 0.2.20 (a gem put in during the step before the take goes with the item)";
}
