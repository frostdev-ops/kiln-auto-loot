// SPDX-License-Identifier: MIT
// Which tagged target one player smashes in one step, as pure rules: no Kiln calls.
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

/// <summary>One player's smash switches after the server's limits.</summary>
internal readonly record struct SmashSwitches(bool On, float Radius, bool Buildables, bool Stones, bool Trees, bool Hives)
{
    /// <summary>The player's settings capped by the server: auto loot off (looting, the F9 switch) turns smashing off as a
    /// whole, as it stops the pickups, and so does "Loot corpses only" (the smash switches keep their values for when it is
    /// off); allowSmash off turns smashing off as a whole (trees and
    /// hives included); allowFelling / allowHives turn their own switch off; the radius is at most maxRadius. Stones count
    /// only with groundLoot on, as for the pickups: with "things on the ground" off a boulder's stone would only be left
    /// lying (seen in a hosted game: boulders kept breaking with ground loot off).</summary>
    public static SmashSwitches Of(PersonalSettings s, ServerLimits limits) => new(
        On: s.Looting && s.Smash && !s.CorpsesOnly && limits.AllowSmash,
        Radius: Math.Min(s.Radius, limits.MaxRadius),
        Buildables: s.SmashBuildables,
        Stones: s.Stones && s.GroundLoot,
        Trees: s.FellTrees && limits.AllowFelling,
        Hives: s.SmashHives && limits.AllowHives);

    /// <summary>Smashing off or no radius: nothing is found at all.</summary>
    public bool Off => !On || Radius <= 0;
}

/// <summary>Who put a smash target where it is, as far as the server can tell (0.2.17). The game gives a prop a player
/// builds the saved UsedItem component (what dismantling gives back); world props have none. Kiln's
/// <c>Build.Prop(entity).Flags</c> reports it as <c>PropFlags.Placed</c> (kiln.build, Kiln 0.2.0-dev.31.35).</summary>
internal enum PropOrigin : byte
{
    /// <summary>Not known (no kiln.build on this server, or it had no answer for this entity): the template decides, as
    /// in 0.2.16.</summary>
    Unknown = 0,
    /// <summary>The world placed it (a ruin's barrel, a village's bale): a buildable-looking template counts as plain.</summary>
    World,
    /// <summary>A player built it (or a mod placed it with an item): never smashed.</summary>
    Placed,
    /// <summary>kiln.build runs but had no answer for this entity (it went away meanwhile, or the call failed): a
    /// buildable-looking template stays, to be safe; the other kinds (templates no item places) as their template says.</summary>
    Unsure,
}

internal static class SmashRules
{
    /// <summary>At most this many hits per player per step (the engine applies at most 4 impacts per target per step);
    /// the nearest targets go first.</summary>
    public const int MaxTargetsPerStep = 4;

    /// <summary>Whether "Also buildable furniture" on smashes furniture a player built (away from bases, as 0.2.16 did,
    /// which could not tell). False by the owner's decision of 2026-11-30: Auto Loot never smashes a prop a player placed,
    /// inside or outside bases, whatever the switches.</summary>
    public const bool SmashPlacedWithBuildables = false;

    /// <summary>Whether a target of <paramref name="kind"/> is smashed. The caller has already
    /// checked the save zone (nothing at all there) and the radius. <paramref name="nearBuildZone"/> is asked only
    /// for the kinds that need it. <paramref name="origin"/>: a prop a player placed is never smashed
    /// (<see cref="SmashPlacedWithBuildables"/>); one the world placed counts as plain when its template is buildable
    /// (Shared, StoneShared, BeehiveShared), still never near a build zone; Unsure leaves a buildable template; Unknown is
    /// 0.2.16's rule.</summary>
    public static bool Wants(SmashKind kind, in SmashSwitches sw, Func<bool> nearBuildZone, PropOrigin origin = PropOrigin.Unknown)
    {
        if (sw.Off) return false;
        switch (origin)
        {
            case PropOrigin.Placed:
                return SmashPlacedWithBuildables && kind is SmashKind.Shared or SmashKind.StoneShared && ByTemplate(kind, sw, nearBuildZone);
            case PropOrigin.Unsure when kind is SmashKind.Shared or SmashKind.StoneShared or SmashKind.BeehiveShared:
                return false;
            case PropOrigin.World when kind is SmashKind.Shared or SmashKind.StoneShared or SmashKind.BeehiveShared:
                // as its plain twin (Smash, Stone, Beehive), with the build-zone check on top
                var plain = kind switch
                {
                    SmashKind.Shared => true,
                    SmashKind.StoneShared => sw.Stones,
                    _ => sw.Hives || sw.Trees,
                };
                return plain && !nearBuildZone();
        }
        return ByTemplate(kind, sw, nearBuildZone);
    }

    /// <summary>The template's kind alone (0.2.16's rule).</summary>
    private static bool ByTemplate(SmashKind kind, in SmashSwitches sw, Func<bool> nearBuildZone)
    {
        return kind switch
        {
            // SmashTag: smash
            SmashKind.Smash => true,
            // SharedTag: only with smashBuildables and not near a build zone
            SmashKind.Shared => sw.Buildables && !nearBuildZone(),
            // StoneTag: boulders are skipped while stones is off; with it on they are smashed as their SmashTag /
            // SharedTag says
            SmashKind.Stone => sw.Stones,
            SmashKind.StoneShared => sw.Stones && sw.Buildables && !nearBuildZone(),
            // TreeTag (trees count only with fellTrees): smashed like a shared target
            SmashKind.Tree => sw.Trees && !nearBuildZone(),
            // smashHives -> SmashTag (SharedTag if buildable); only fellTrees -> TreeTag
            SmashKind.Beehive => sw.Hives || (sw.Trees && !nearBuildZone()),
            SmashKind.BeehiveShared => sw.Hives
                ? sw.Buildables && !nearBuildZone()
                : sw.Trees && !nearBuildZone(),
            _ => false,
        };
    }
}
