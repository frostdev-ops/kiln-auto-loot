// SPDX-License-Identifier: MIT
// Kiln's moves like a pickup (MoveOptions.AsPickup, Kiln 0.2.0-dev.32.11): a slot move into a player that commits does
// so the way the game's own loot-all does, with the game's pickup notice (its PickupEvent with the player as receiver and
// the container as source, the "+N" popup, item-obtained knowledge). Loot Leveler and other mods that react to the game's
// pickups then see the gear Auto Loot moves out of a chest. Slots, ledger and statuses are the plain move's.
//
// Written for the 0.2.0-dev.31.35 SDK, which has neither the flag nor Items.PickupMovesAvailable: the flag is its value
// (16, MoveOptions.AsPickup's value in Kiln 0.2.0-dev.32.24 too), and the check is the capability Kiln documents behind
// Items.PickupMovesAvailable (items.move.pickup, docs/kiln/services/items.md "Moves like a pickup"). An older Kiln has no
// such row, so the check is false there and every move stays a plain one, as before. (Kiln answers an AsPickup move
// Unavailable, with nothing moved, where the capability is off; the property's other half, moves running right now, a
// plain move needs as well.) Since 0.2.31 the mod builds on Kiln 0.2.0-dev.32.24 and needs it; this stays as reviewed.
using Kiln;

// KILN121: optional; a false answer keeps the plain move
#pragma warning disable KILN121

namespace KilnAutoLoot.Server;

internal static class PickupMoves
{
    /// <summary>MoveOptions.AsPickup (Kiln 0.2.0-dev.32.11; not in the 0.2.0-dev.31.35 SDK). Kiln 0.2.0-dev.32.10 and
    /// older ignore the value (a plain move), but Auto Loot only sends it where <see cref="Available"/> says so.</summary>
    internal const MoveOptions AsPickup = (MoveOptions)16;

    /// <summary>The capability behind Items.PickupMovesAvailable: kiln.items arms the game's pickup notice on this build.</summary>
    internal const string Capability = "items.move.pickup";

    /// <summary>Moves like a pickup work here (a Kiln dictionary lookup; read when a container is emptied, so a row Kiln
    /// lowers later counts from the next take on).</summary>
    public static bool Available
    {
        get
        {
            try { return Capabilities.Is(Capability); }
            catch (Exception e) when (e is InvalidOperationException or KilnUnavailableException) { return false; }
        }
    }

    /// <summary>The options of one slot move: <see cref="AsPickup"/> when asked for and the destination is a player (the
    /// game never names anything else as a pickup's receiver); otherwise a plain move.</summary>
    public static MoveOptions Options(bool asPickup, EntityId to) => asPickup && to.IsPlayer ? AsPickup : MoveOptions.None;

    /// <summary>kiln.log's line at a world's start: how Auto Loot's slot moves go in this world.</summary>
    public static string Line(bool available) => available
        ? $"slot moves: like a pickup ({Capability}): gear Auto Loot moves out of a chest or corpse comes with the game's " +
          "pickup notice, so other mods' pickup handlers (Loot Leveler) see it"
        : $"slot moves: plain ({Why()}): other mods' pickup handlers do not see what Auto Loot moves out of a chest or " +
          "corpse (moves like a pickup need Kiln 0.2.0-dev.32.11 or newer)";

    private static string Why()
    {
        try { return Capabilities.Why(Capability); }
        catch (Exception e) when (e is InvalidOperationException or KilnUnavailableException) { return e.Message; }
    }
}
