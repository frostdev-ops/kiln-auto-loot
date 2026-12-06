// SPDX-License-Identifier: MIT
// Line of sight that sees doors (VoxelSightOptions.SeeDoors, Kiln 0.2.0-dev.32.12). Kiln's line of sight sees terrain and
// building voxels only, so a closed door hid nothing, and Auto Loot took (and smashed) what stood behind one. With
// SeeDoors a closed (or closing) door on the line hides what is behind it, an open (or opening) one does not, and a door
// Kiln cannot judge (DoorStateUnknown, DoorShapeUnknown) leaves a clear line "not known", never visible: the target is
// left, as for any check without an answer. DoorIndexUnavailable (Kiln's list of doors is being rebuilt, for example
// after entities came or went) is "ask again soon", like the step's ray budget (docs/kiln/services/queries.md "Doors").
//
// Written for the 0.2.0-dev.31.35 SDK, which has neither VoxelSightOptions.SeeDoors nor VoxelSightResult.Door: both are
// bound once by reflection (the shape checked), and SeeDoors is set only while Kiln's capability queries.doors is on
// (Kiln throws for SeeDoors without it). On an older Kiln the property is not there, so line of sight stays voxels only,
// as in 0.2.21. Since 0.2.31 the mod builds on Kiln 0.2.0-dev.32.24 and needs it, so both always bind there (the offline
// tests check SeeDoors against 32.24); the binding stays as it was reviewed.
using System.Reflection;
using Kiln;

// KILN121: optional; a false answer keeps the voxels-only check
#pragma warning disable KILN121

namespace KilnAutoLoot.Server;

internal static class DoorSight
{
    /// <summary>The Kiln that sees doors on a line of sight.</summary>
    internal const string KilnVersion = "0.2.0-dev.32.12";

    /// <summary>The capability behind SeeDoors and Doors.State.</summary>
    internal const string Capability = "queries.doors";

    /// <summary>The refusal of an incomplete list of doors: no answer yet, ask again after Kiln's next refresh.</summary>
    internal const string IndexUnavailable = "DoorIndexUnavailable";

    /// <summary>A door's name when Kiln gave none (Kiln's DisplayName is never empty; this is for a shape it lacks).</summary>
    internal const string Unnamed = "door";

    private static readonly PropertyInfo? SeeDoors = Property(typeof(VoxelSightOptions), "SeeDoors", typeof(bool), setter: true);
    private static readonly PropertyInfo? Door = Property(typeof(VoxelSightResult), "Door", null, setter: false);
    private static readonly PropertyInfo? DisplayName =
        Door is { } door ? Property(door.PropertyType, "DisplayName", typeof(string), setter: false) : null;

    /// <summary>A public instance property of <paramref name="type"/> with this shape, or null.</summary>
    internal static PropertyInfo? Property(Type type, string name, Type? propertyType, bool setter)
    {
        try
        {
            var p = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (p?.GetMethod is null || (setter && p.SetMethod is null) ||
                (propertyType is not null && p.PropertyType != propertyType))
                return null;
            return p;
        }
        catch (AmbiguousMatchException)
        {
            return null;
        }
    }

    /// <summary>This host's Kiln has SeeDoors (<see cref="KilnVersion"/> or newer), whether or not it works here.</summary>
    internal static bool Installed => SeeDoors is not null;

    /// <summary>Line of sight sees doors here right now (a Kiln dictionary lookup, read for each check, so a capability
    /// Kiln lowers later never makes a check throw).</summary>
    internal static bool Available
    {
        get
        {
            if (!Installed) return false;
            try { return Capabilities.Is(Capability); }
            catch (Exception e) when (e is InvalidOperationException or KilnUnavailableException) { return false; }
        }
    }

    /// <summary>A copy of <paramref name="options"/> (null: Kiln's defaults) that also sees doors; null where this Kiln has
    /// no SeeDoors (or it could not be set: voxels only then, never a failed world start).</summary>
    internal static VoxelSightOptions? With(VoxelSightOptions? options)
    {
        if (SeeDoors is not { } p) return null;
        try { return Set((options ?? new VoxelSightOptions()) with { }, p); }
        catch (Exception e) when (e is TargetInvocationException or ArgumentException or MethodAccessException) { return null; }
    }

    /// <summary>Sets SeeDoors (<paramref name="seeDoors"/>, an init-only property) on a copy nobody else holds yet.</summary>
    internal static T Set<T>(T options, PropertyInfo seeDoors) where T : class
    {
        seeDoors.SetValue(options, true);
        return options;
    }

    /// <summary>A door Kiln could not judge on an otherwise clear line: the target is not visible (left until a check
    /// answers).</summary>
    internal static bool Undecided(string? reason) => reason is "DoorStateUnknown" or "DoorShapeUnknown";

    /// <summary>The name of the door that decided <paramref name="r"/> (VoxelSightResult.Door's DisplayName), or
    /// <see cref="Unnamed"/>.</summary>
    internal static string NameOf(VoxelSightResult r)
    {
        try
        {
            return Door?.GetValue(r) is { } door && DisplayName?.GetValue(door) is string { Length: > 0 } name ? name : Unnamed;
        }
        catch (Exception e) when (e is TargetException or TargetInvocationException or MethodAccessException)
        {
            return Unnamed;
        }
    }

    /// <summary>kiln.log's line at a world's start: whether line of sight sees doors in this world.</summary>
    internal static string Line(bool installed, bool available) => available
        ? $"line of sight: sees doors ({Capability}): a closed door hides what is behind it, an open one does not, and a " +
          "door the server cannot judge leaves the target until a check answers (counter log: sightDoor=)"
        : $"line of sight: voxels only ({Why(installed)}): a closed door does not hide what is behind it (doors need " +
          $"Kiln {KilnVersion} or newer)";

    private static string Why(bool installed)
    {
        if (!installed) return $"this Kiln has no {nameof(VoxelSightOptions)}.SeeDoors";
        try { return Capabilities.Why(Capability); }
        catch (Exception e) when (e is InvalidOperationException or KilnUnavailableException) { return e.Message; }
    }
}
