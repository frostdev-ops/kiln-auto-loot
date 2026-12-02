// SPDX-License-Identifier: MIT
// Kiln's items received (ItemsReceivedEvent, Kiln 0.2.0-dev.32.11): every item that enters a player's inventories,
// whoever put it there, with a piece of gear's item entity and stamp (Ref), where it came from (Kind: Inventory, World,
// Created) and the id of the mod whose Kiln call put it there (Mod; "kiln" for Kiln's own work, null for the game). The
// salvage rules take two arrivals from it that nothing else names exactly: gear picked up loose from the ground (World,
// the game's own pickup), and the levelled copy Loot Leveler hands over in place of looted gear (Mod "loot-leveler").
//
// This build stays on the published 0.2.0-dev.31.35 SDK, which has neither the event nor Items.ReceivedEventsAvailable,
// so both are bound once by reflection (the event's shape checked property by property) and the handler is subscribed
// through Events.On<T> with the bound type. On an older Kiln the type is not there (Installed false): nothing is
// subscribed, and those two arrivals are left to the player as before.
using System.Reflection;
using System.Runtime.ExceptionServices;
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

/// <summary>Kiln's <c>ReceivedKind</c> codes (stable, only ever added to; an unknown code reads as Unknown).</summary>
public enum ReceivedFrom
{
    Unknown = 0,
    /// <summary>Taken out of another inventory (Source: that holder).</summary>
    Inventory = 1,
    /// <summary>Picked up or gathered: the game made the items from a loose item or a plant (Source).</summary>
    World = 2,
    /// <summary>Made new with no source: crafting, a reward, a mod's give.</summary>
    Created = 3,
}

/// <summary>One ItemsReceivedEvent as the salvage rules read it. <see cref="Item"/>: the gear's item entity and stamp
/// (no entity for a plain stack, stamp 0 while item instances are off).</summary>
internal readonly record struct ReceivedItem(EntityId Player, ItemKey Item, ReceivedFrom Kind, EntityId Source, bool Pickup,
    string? Mod, ulong Step);

internal static class ReceivedEvents
{
    /// <summary>The Kiln that ships the event.</summary>
    internal const string KilnVersion = "0.2.0-dev.32.11";

    /// <summary>The capability behind Items.ReceivedEventsAvailable.</summary>
    internal const string Capability = "items.received";

    /// <summary>The event's full name in Kiln.Items.</summary>
    internal const string EventName = "Kiln.ItemsReceivedEvent";

    /// <summary>How the rules name a piece picked up loose from the ground.</summary>
    internal const string Pickup = "pickup";

    /// <summary>How the rules name a levelled copy of looted gear.</summary>
    internal const string Levelled = "auto loot, levelled";

    /// <summary>The mods whose gear handed to a player is a levelled copy of world loot: Loot Leveler (Nexus mod 322), by
    /// the id its kiln.mod.json gives it, as Kiln lists it in state/mods.json. Gear any other mod gives is never ruled.</summary>
    internal static readonly IReadOnlySet<string> LevelingMods = new HashSet<string>(StringComparer.Ordinal) { "loot-leveler" };

    /// <summary>The event's type and the properties the rules read, checked against 32.11's shape.</summary>
    internal sealed class Binding(Type @event, Func<bool> ready, PropertyInfo player, PropertyInfo itemEntity, PropertyInfo itemRef,
        PropertyInfo kind, PropertyInfo source, PropertyInfo pickup, PropertyInfo mod, PropertyInfo step)
    {
        public Type Event { get; } = @event;

        /// <summary>Items.ReceivedEventsAvailable (Kiln's own live answer).</summary>
        public Func<bool> Ready { get; } = ready;

        /// <summary>One event as the rules read it.</summary>
        public ReceivedItem Read(object e)
        {
            var r = (ItemInstanceRef)itemRef.GetValue(e)!;
            var k = Convert.ToInt32(kind.GetValue(e));
            return new ReceivedItem((EntityId)player.GetValue(e)!, new ItemKey((EntityId)itemEntity.GetValue(e)!, r.Entity.Serial),
                k is >= 0 and <= (int)ReceivedFrom.Created ? (ReceivedFrom)k : ReceivedFrom.Unknown,
                (EntityId)source.GetValue(e)!, (bool)pickup.GetValue(e)!, (string?)mod.GetValue(e), (ulong)step.GetValue(e)!);
        }
    }

    private static readonly Binding? Bound = Bind(typeof(Items).Assembly.GetType(EventName), typeof(Items));

    /// <summary>The event type <paramref name="ev"/> (Kiln 32.11's ItemsReceivedEvent, null on an older Kiln) and
    /// <c>ReceivedEventsAvailable</c> on <paramref name="items"/> (Kiln's <see cref="Items"/>): both with 32.11's shape, or
    /// null.</summary>
    internal static Binding? Bind(Type? ev, Type items)
    {
        if (ev is null || !typeof(KilnEvent).IsAssignableFrom(ev) || ev.IsAbstract) return null;
        try
        {
            PropertyInfo? Prop(string name, Type type) =>
                ev.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) is { GetMethod: not null } p && p.PropertyType == type ? p : null;
            var kind = ev.GetProperty("Kind", BindingFlags.Public | BindingFlags.Instance);
            if (kind is not { GetMethod: not null, PropertyType.IsEnum: true } || Enum.GetUnderlyingType(kind.PropertyType) != typeof(int))
                return null;
            var ready = items.GetProperty("ReceivedEventsAvailable", BindingFlags.Public | BindingFlags.Static)?.GetMethod;
            if (ready is null || ready.ReturnType != typeof(bool)) return null;
            if (Prop("Player", typeof(EntityId)) is not { } player || Prop("ItemEntity", typeof(EntityId)) is not { } itemEntity ||
                Prop("Ref", typeof(ItemInstanceRef)) is not { } itemRef || Prop("Source", typeof(EntityId)) is not { } source ||
                Prop("Pickup", typeof(bool)) is not { } pickup || Prop("Mod", typeof(string)) is not { } mod ||
                Prop("Step", typeof(ulong)) is not { } step)
                return null;
            return new Binding(ev, ready.CreateDelegate<Func<bool>>(), player, itemEntity, itemRef, kind, source, pickup, mod, step);
        }
        catch (Exception e) when (e is ArgumentException or AmbiguousMatchException or MissingMethodException)
        {
            return null;
        }
    }

    /// <summary>This host's Kiln has the event (<see cref="KilnVersion"/> or newer), whether or not it runs right now.</summary>
    internal static bool Installed => Bound is not null;

    /// <summary>The event can be posted here (Kiln's own answer, read live; false on an older Kiln).</summary>
    internal static bool Available => Ready(Bound);

    internal static bool Ready(Binding? b)
    {
        try { return b?.Ready() == true; }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { return false; }
    }

    /// <summary>Subscribes <paramref name="handler"/> to the event (Installed only).</summary>
    internal static EventSubscription On(Action<ReceivedItem> handler) =>
        On(Bound ?? throw new InvalidOperationException($"no items-received event (needs Kiln {KilnVersion} or newer)"), handler);

    /// <summary>Subscribes <paramref name="handler"/> to <paramref name="b"/>'s event type, as Events.On&lt;T&gt; would.</summary>
    internal static EventSubscription On(Binding b, Action<ReceivedItem> handler)
    {
        var on = typeof(ReceivedEvents).GetMethod(nameof(OnType), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(b.Event);
        Action<object> read = e => handler(b.Read(e));
        try { return (EventSubscription)on.Invoke(null, [read])!; }
        catch (TargetInvocationException e) when (e.InnerException is { } inner)
        {
            ExceptionDispatchInfo.Throw(inner);
            throw;
        }
    }

    private static EventSubscription OnType<T>(Action<object> handler) where T : KilnEvent => Events.On<T>(e => handler(e));

    /// <summary>How the rules take this arrival: a piece picked up loose from the ground (<see cref="Pickup"/>: Kind World
    /// with the game's pickup notice, as the game defines a pickup, so also a piece the player dropped and picked up
    /// again, as in 0.2.20), or a copy a leveling mod handed over (<see cref="Levelled"/>); null for anything else
    /// (another inventory, crafting, a give by a mod not in <see cref="LevelingMods"/>, Kiln's own work, a plain stack, an
    /// item with no stamp).</summary>
    internal static string? How(ReceivedItem r)
    {
        if (!r.Player.IsPlayer || r.Item.Entity.IsNone || r.Item.Stamp == 0) return null;
        if (r.Mod is { } mod) return LevelingMods.Contains(mod) ? Levelled : null;
        // the game's own pickup: it made the item from the loose one it names, and sent its pickup notice for it
        return r.Kind == ReceivedFrom.World && r.Pickup ? Pickup : null;
    }

    /// <summary>kiln.log's line at a world's start: whether the salvage rules see ground pickups and Loot Leveler's
    /// copies. <paramref name="error"/>: why subscribing failed, if it did.</summary>
    internal static string Line(bool installed, bool available, string? error) =>
        installed && available && error is null
            ? $"items received: on ({Capability}): salvage rules also take gear picked up loose from the ground and " +
              "Loot Leveler's levelled copies of looted gear, each by its exact item entity and stamp"
            : $"items received: off ({Why(installed, error)}): salvage rules leave gear picked up loose from the ground " +
              "and Loot Leveler's copies of looted gear to the player";

    private static string Why(bool installed, string? error)
    {
        if (!installed) return $"Kiln {KilnVersion} or newer has the event";
        if (error is not null) return $"could not subscribe: {error}";
        try { return Capabilities.Why(Capability); }
        catch (Exception e) when (e is InvalidOperationException or KilnUnavailableException) { return e.Message; }
    }
}
