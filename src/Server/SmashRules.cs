// SPDX-License-Identifier: MIT
// Which tagged target one player smashes in one step, as pure rules: no Kiln calls.
using Kiln;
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

    private enum Want : byte { No, Yes, AwayFromBuildZone }

    /// <summary>Whether a target of <paramref name="kind"/> is smashed. The caller has already
    /// checked the save zone (nothing at all there) and the radius. <paramref name="nearBuildZone"/> is asked only
    /// for the kinds that need it. <paramref name="origin"/>: a prop a player placed is never smashed
    /// (<see cref="SmashPlacedWithBuildables"/>); one the world placed counts as plain when its template is buildable
    /// (Shared, StoneShared, BeehiveShared), still never near a build zone; Unsure leaves a buildable template; Unknown is
    /// 0.2.16's rule.</summary>
    public static bool Wants(SmashKind kind, in SmashSwitches sw, Func<bool> nearBuildZone, PropOrigin origin = PropOrigin.Unknown) =>
        Evaluate(kind, sw, origin) switch
        {
            Want.Yes => true,
            Want.AwayFromBuildZone => !nearBuildZone(),
            _ => false,
        };

    /// <summary>Allocation-free overload for <see cref="Smash"/>: queries <paramref name="world"/> at most once per pass
    /// through <paramref name="near"/> and only when the switches and origin defer to the build zone.</summary>
    internal static bool Wants(SmashKind kind, in SmashSwitches sw, PropOrigin origin, ISmashWorld world, EntityId player,
        ref bool? near) =>
        Evaluate(kind, sw, origin) switch
        {
            Want.Yes => true,
            Want.AwayFromBuildZone => !(near ??= world.NearBuildZone(player)),
            _ => false,
        };

    private static Want Evaluate(SmashKind kind, in SmashSwitches sw, PropOrigin origin)
    {
        if (sw.Off) return Want.No;
        switch (origin)
        {
            case PropOrigin.Placed:
                if (!SmashPlacedWithBuildables || kind is not (SmashKind.Shared or SmashKind.StoneShared)) return Want.No;
                break;
            case PropOrigin.Unsure when kind is SmashKind.Shared or SmashKind.StoneShared or SmashKind.BeehiveShared:
                return Want.No;
            case PropOrigin.World when kind is SmashKind.Shared or SmashKind.StoneShared or SmashKind.BeehiveShared:
                // as its plain twin (Smash, Stone, Beehive), with the build-zone check on top
                var plain = kind switch
                {
                    SmashKind.Shared => true,
                    SmashKind.StoneShared => sw.Stones,
                    _ => sw.Hives || sw.Trees,
                };
                return plain ? Want.AwayFromBuildZone : Want.No;
        }
        return ByTemplate(kind, sw);
    }

    /// <summary>Whether the player's item filter leaves a tree standing (0.2.24, IamSky009): the game hands what a felled
    /// tree gives straight to whoever brought it down, so the skip list never saw the wood, resin and twigs. A tree is
    /// judged as a bush or crop is (LootRules.Decide, a harvest): the whole yield comes at once, so in skip mode one
    /// skipped item leaves it (<paramref name="item"/> = the first such item), and a tree whose yield is not known is
    /// brought down (nothing on it is known to be skipped). With a picking filter (only mode, or gather focus, which
    /// passes over the skip list) it needs at least one item the filter takes, and one whose yield is not known stays.
    /// No filter (null): nothing is left for it. <see cref="ItemRefusal.None"/> = bring it down.
    /// <paramref name="cutDown"/> (0.2.25, "Trees with skipped items: Cut down", <see cref="CutsSkippedTrees"/>): what the
    /// filter leaves stays on the ground (PickupHold), so in skip mode a tree comes down for any one item it gives that
    /// is not skipped, as a picking filter's tree does; one whose every known item is skipped stays (<paramref name="item"/>
    /// = its first), as felling it would give the player nothing. An unknown yield still comes down in skip mode.
    /// <paramref name="ignoreSkip"/>: inside a Flame Altar build zone with LootSkippedInBase on, skip mode leaves
    /// no tree standing; picking filters still apply.</summary>
    public static ItemRefusal TreeLeft(IReadOnlyList<uint> yield, ItemFilter? filter, out uint item, bool cutDown = false,
        bool ignoreSkip = false)
    {
        item = 0;
        if (filter is null) return ItemRefusal.None;
        // Indexed access avoids allocating a list/array enumerator for every tree in the scan.
        if (filter.Picks)
        {
            for (var i = 0; i < yield.Count; i++) if (filter.Allows(yield[i])) return ItemRefusal.None;
            return filter.Unlisted;
        }
        if (ignoreSkip) return ItemRefusal.None;
        if (cutDown)
        {
            if (yield.Count == 0) return ItemRefusal.None;
            for (var i = 0; i < yield.Count; i++) if (!filter.Skip.Contains(yield[i])) return ItemRefusal.None;
            item = yield[0];
            return ItemRefusal.Skipped;
        }
        for (var i = 0; i < yield.Count; i++)
            if (filter.Skip.Contains(yield[i]))
            {
                item = yield[i];
                return ItemRefusal.Skipped;
            }
        return ItemRefusal.None;
    }

    /// <summary>Whether "Trees with skipped items: Cut down" is in effect for a player (0.2.25): they chose it, Auto Loot
    /// cuts trees for them (<see cref="SmashSwitches.Of"/>: auto loot, smash and fellTrees on, the server's limits, not
    /// "Loot corpses only"), and <paramref name="holdWorks"/>: this server can keep walk-over pickups on the ground
    /// (Kiln's events.pickup, PickupHold). Without that the choice changes nothing: a tree with a skipped item stays
    /// standing, as in 0.2.24, so the skip list still holds. Allocation-free.</summary>
    public static bool CutsSkippedTrees(PersonalSettings s, ServerLimits limits, bool holdWorks)
    {
        if (!holdWorks || s.TreesWithSkipped != SkippedTrees.CutDown) return false;
        var sw = SmashSwitches.Of(s, limits);
        return !sw.Off && sw.Trees;
    }

    /// <summary>The template's kind alone (0.2.16's rule).</summary>
    private static Want ByTemplate(SmashKind kind, in SmashSwitches sw)
    {
        return kind switch
        {
            // SmashTag: smash
            SmashKind.Smash => Want.Yes,
            // SharedTag: only with smashBuildables and not near a build zone
            SmashKind.Shared => sw.Buildables ? Want.AwayFromBuildZone : Want.No,
            // StoneTag: boulders are skipped while stones is off; with it on they are smashed as their SmashTag /
            // SharedTag says
            SmashKind.Stone => sw.Stones ? Want.Yes : Want.No,
            SmashKind.StoneShared => sw.Stones && sw.Buildables ? Want.AwayFromBuildZone : Want.No,
            // TreeTag (trees count only with fellTrees): smashed like a shared target
            SmashKind.Tree => sw.Trees ? Want.AwayFromBuildZone : Want.No,
            // smashHives -> SmashTag (SharedTag if buildable); only fellTrees -> TreeTag
            SmashKind.Beehive => sw.Hives ? Want.Yes : sw.Trees ? Want.AwayFromBuildZone : Want.No,
            SmashKind.BeehiveShared => sw.Hives
                ? (sw.Buildables ? Want.AwayFromBuildZone : Want.No)
                : (sw.Trees ? Want.AwayFromBuildZone : Want.No),
            _ => Want.No,
        };
    }
}
