// SPDX-License-Identifier: MIT
namespace KilnAutoLoot.Core;

/// <summary>Whether a group is allowed: switches, then the group radius, then the yield against the ignore list.</summary>
public static class LootRules
{
    /// <summary>The group a target is judged as: a released enemy (a dead one) counts as a corpse.</summary>
    public static Group EffectiveGroup(TemplateRule rule, bool released) =>
        rule.Group == Group.Enemy && released ? Group.Corpse : rule.Group;

    /// <param name="released">a container target the game would release, or a dead enemy.
    /// Pickups pass false.</param>
    /// <param name="distanceSquared">squared distance from the player; below 0 = unknown, no radius check.</param>
    /// <param name="noticeItem">the first ignored yield id when the verdict is <see cref="Verdict.YieldIgnored"/>, else 0.
    /// The caller passes it to <see cref="NoticeBook.ShouldNotify"/>.</param>
    /// <remarks>A living enemy or the boss group is <see cref="Verdict.GroupOff"/> (it is counted there); the caller
    /// checks "not released" for containers itself (<see cref="Verdict.NotReleased"/>) and the enemy-near rule.</remarks>
    public static Verdict Decide(TemplateRule? rule, bool released, float distanceSquared, PersonalSettings s, IgnoreList ignore,
        out uint noticeItem) =>
        Decide(rule, released, distanceSquared, s, ItemFilter.SkipOnly(ignore), out noticeItem);

    /// <summary>The first item of the template's yield that is on the skip list, 0 = none (or no known yield).</summary>
    public static uint FirstIgnoredYield(TemplateRule rule, IgnoreList ignore)
    {
        foreach (var id in rule.Yield) if (ignore.Contains(id)) return id;
        return 0;
    }

    /// <summary>As above, with the player's whole item filter. Skip mode judges the yield against the skip list as
    /// always. A picking filter (only mode, gather focus) judges a container-path target by its yield: a harvest
    /// (plant, crop, heap) needs at least one yield item the filter takes (the whole yield comes along, so the rest of
    /// it is taken too) and is refused without a known yield. Pickups (<paramref name="released"/> false) are judged by
    /// their own item, not here. A released corpse (a dead enemy too) or chest is never refused by its yield, in either
    /// mode (0.2.8): the yield is only what the game data says it can give (its default inventory), and loot the game
    /// adds at the death can be missing from it; it is read and judged slot by slot. A creature's pile (drop) keeps the
    /// yield check, as its contents cannot always be read. <paramref name="inBase"/>: the player is in or near a base (GamePlayer.NearBase): ripe crops
    /// follow cropsInBase there (fields in a base may be decoration), crops elsewhere. A plant or ground template flagged
    /// grown (a world plant a planted crop grows into: algae, wheat, pumpkins) counts as a crop in a base (cropsInBase,
    /// the crop radius) and as what it is elsewhere.
    /// <para>"Loot corpses only" (<see cref="PersonalSettings.CorpsesOnly"/>): only the corpse path, whatever the other
    /// switches say (they keep their values). Corpses (a dead enemy, an enemy's corpse, the parts and bones a creature
    /// leaves) are taken, also with corpses off; a boss or mini boss one as bosses says, an elite one as elites says
    /// (<see cref="CorpseKind"/>). A pickup that <paramref name="drop"/> says a defeated enemy dropped
    /// (<see cref="DropSourceOf"/>) is judged as that enemy's corpse: the corpse radius, the bosses switch for a boss's,
    /// the elites switch for an elite's. Everything else is <see cref="Verdict.GroupOff"/>. Without it
    /// <paramref name="drop"/> changes nothing: an enemy's drop on the ground is ground loot, as before.</para></summary>
    public static Verdict Decide(TemplateRule? rule, bool released, float distanceSquared, PersonalSettings s, ItemFilter filter,
        out uint noticeItem, bool inBase = false, DropSource drop = DropSource.None, bool inAltarBase = false)
    {
        var ignore = filter.Skip;
        noticeItem = 0;
        if (rule is null) return Verdict.UnknownTemplate;   // unknown = never
        var group = EffectiveGroup(rule, released);
        if (inBase && (rule.Flags & TemplateFlags.Grown) != 0 && group is Group.Plant or Group.Ground) group = Group.Farm;
        var kind = group == Group.Corpse ? CorpseKind(rule.Flags) : DropSource.None;
        if (s.CorpsesOnly && group != Group.Corpse)
        {
            // what a defeated enemy dropped on the ground goes with its corpse; nothing else is looted
            if (released || drop == DropSource.None || group is not (Group.Ground or Group.Collectible)) return Verdict.GroupOff;
            group = Group.Corpse;
            kind = drop;
        }
        bool leftToPlayer = KindOff(kind, s);
        bool off = s.CorpsesOnly ? leftToPlayer : group switch
        {
            Group.Ground => !s.GroundLoot || ((rule.Flags & TemplateFlags.Stone) != 0 && !s.Stones) ||
                            ((rule.Flags & TemplateFlags.Decor) != 0 && !s.OldBooks),
            Group.Collectible => !s.Collectibles,
            Group.Plant => !s.Plants,
            Group.Farm => inBase ? !s.CropsInBase : !s.Crops,
            Group.Critter => !s.Critters,
            Group.Corpse => !s.Corpses || leftToPlayer,
            Group.Chest => !s.Chests,
            Group.Boss or Group.Enemy => true,
            Group.Fish => !s.Fish,
            Group.Livestock => !s.AnimalProduce,
            _ => false,
        };
        if (off) return Verdict.GroupOff;
        if (distanceSquared >= 0)   // the group radius
        {
            float r = GroupRadius(group, s);
            if (distanceSquared > r * r) return Verdict.RadiusOut;
        }
        // a corpse, chest or refilling plant is read and judged slot by slot (its live inventory holds what is ready)
        if (released && (group == Group.Chest || (group == Group.Corpse && (rule.Flags & TemplateFlags.Drop) == 0) ||
            (rule.Flags & TemplateFlags.Refill) != 0))
            return Verdict.Allowed;
        if (filter.Picks)
        {
            if (!released) return Verdict.Allowed;
            bool harvest = group is Group.Plant or Group.Farm or Group.Ground;
            if (rule.Yield.Count == 0 && !harvest) return Verdict.Allowed;
            foreach (var id in rule.Yield) if (filter.Allows(id)) return Verdict.Allowed;
            return filter.Focus != 0 ? Verdict.NotFocus : Verdict.NotListed;
        }
        if (!(s.LootSkippedInBase && inAltarBase) && rule.Yield.Count > 0)   // the yield against the ignore list
        {
            bool harvested = group is Group.Plant or Group.Farm or Group.Ground;
            uint first = 0;
            bool allIgnored = true;
            foreach (var id in rule.Yield)
            {
                if (ignore.Contains(id)) { if (first == 0) first = id; }
                else allIgnored = false;
            }
            if (first != 0 && (allIgnored || harvested)) { noticeItem = first; return Verdict.YieldIgnored; }
        }
        return Verdict.Allowed;
    }

    /// <summary>The radius a group is checked against: its own if above 0, else radius.
    /// Pass the effective group (a released enemy = <see cref="Group.Corpse"/>); critters, fish and unknown use radius.</summary>
    public static float GroupRadius(Group group, PersonalSettings s)
    {
        float r = group switch
        {
            Group.Ground => s.GroundRadius,
            Group.Collectible => s.CollectiblesRadius,
            Group.Plant => s.PlantsRadius,
            Group.Farm => s.CropsRadius,
            Group.Corpse => s.CorpsesRadius,
            Group.Chest => s.ChestsRadius,
            _ => 0,
        };
        return r > 0 ? r : s.Radius;
    }

    /// <summary>Which switch an enemy's corpse (a dead enemy too) of a template with these flags follows (0.2.26):
    /// <see cref="DropSource.Boss"/> for a boss or mini boss (bosses), <see cref="DropSource.Elite"/> for an elite
    /// (elites), else <see cref="DropSource.Enemy"/> (only corpses). A template flagged both boss and elite is a boss:
    /// the boss loot a player keeps bosses off for comes with it.</summary>
    public static DropSource CorpseKind(TemplateFlags flags) =>
        (flags & TemplateFlags.Boss) != 0 ? DropSource.Boss
        : (flags & TemplateFlags.Elite) != 0 ? DropSource.Elite
        : DropSource.Enemy;

    /// <summary>Whether the player's switches leave a corpse or drop of this kind to the player: a boss's with bosses
    /// off, an elite's with elites off; anything else never.</summary>
    public static bool KindOff(DropSource kind, PersonalSettings s) => kind switch
    {
        DropSource.Boss => !s.Bosses,
        DropSource.Elite => !s.Elites,
        _ => false,
    };

    /// <summary>Whether a pickup is what a defeated enemy dropped, for "Loot corpses only": one only enemies drop
    /// (from-enemy) always is; one other things drop too (maybe-from-enemy) is when <paramref name="whereEnemiesFell"/>
    /// says an enemy fell near it (asked only then); anything else is not.</summary>
    public static DropSource DropSourceOf(TemplateFlags flags, Func<DropSource> whereEnemiesFell) =>
        (flags & TemplateFlags.FromEnemy) != 0 ? DropSource.Enemy
        : (flags & TemplateFlags.MaybeFromEnemy) != 0 ? whereEnemiesFell()
        : DropSource.None;

    /// <summary>max(radius, every group radius); with "Loot corpses only" the corpse radius alone (nothing else is
    /// looted, and an enemy's drop is judged by its corpse's radius).</summary>
    public static float SearchRadius(PersonalSettings s)
    {
        if (s.CorpsesOnly) return GroupRadius(Group.Corpse, s);
        float r = s.Radius;
        if (s.GroundRadius > r) r = s.GroundRadius;
        if (s.CollectiblesRadius > r) r = s.CollectiblesRadius;
        if (s.PlantsRadius > r) r = s.PlantsRadius;
        if (s.CropsRadius > r) r = s.CropsRadius;
        if (s.CorpsesRadius > r) r = s.CorpsesRadius;
        if (s.ChestsRadius > r) r = s.ChestsRadius;
        return r;
    }

    /// <summary>The slot filter: true = this item stays in the container.</summary>
    public static bool KeepInContainer(uint itemId, PersonalSettings s, QuestItems quest, IgnoreList ignore) =>
        Slot(itemId, s, quest, ignore) != SlotRule.Take;

    /// <summary>The slot filter with the player's whole item filter and the rarity rule, in this order: quest item, the
    /// item filter (skip list, only list or gather focus), gear below minGearRarity, take.</summary>
    /// <param name="rarity">the slot's rarity (<see cref="GearRules.UnknownRarity"/> when not known).</param>
    public static SlotRule Slot(uint itemId, int rarity, PersonalSettings s, QuestItems quest, ItemFilter filter, ItemTable items,
        bool inAltarBase = false)
    {
        if (s.LeaveQuestItems && quest.Contains(itemId)) return SlotRule.KeepQuest;
        switch (filter.Check(itemId, s.LootSkippedInBase && inAltarBase))
        {
            case ItemRefusal.Skipped: return SlotRule.KeepIgnored;
            case ItemRefusal.NotListed: return SlotRule.KeepNotListed;
            case ItemRefusal.NotFocus: return SlotRule.KeepNotFocus;
        }
        if (GearRules.BelowMin(itemId, rarity, s.MinGearRarity, items)) return SlotRule.KeepRarity;
        return SlotRule.Take;
    }

    /// <summary>The slot filter with its reason, in this order: quest item first, then ignored.</summary>
    public static SlotRule Slot(uint itemId, PersonalSettings s, QuestItems quest, IgnoreList ignore)
    {
        if (s.LeaveQuestItems && quest.Contains(itemId)) return SlotRule.KeepQuest;
        if (ignore.Contains(itemId)) return SlotRule.KeepIgnored;
        return SlotRule.Take;
    }
}
