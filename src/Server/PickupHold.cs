// SPDX-License-Identifier: MIT
// 0.2.25 (IamSky009's idea): "Trees with skipped items: Cut down, leave skipped items on the ground".
// A tree Auto Loot brings down drops what it gives as loose pickups 2-5 m away, and the game's walk-over pickup flies
// them to a player standing close (lab 2026-12-03, dev32/out/autoloot-0224/fellground-lab): that, not the felling, is
// what put skipped wood in the bag. While a player has the choice in effect (SmashRules.CutsSkippedTrees), Kiln's
// ItemPickingUpEvent (kiln.decisions, events.pickup) is canceled for every item that player's filter leaves, by the loot
// loop's own rule (ItemFilter.Check: the skip list, the only list, the gather focus), so it stays on the ground. Taking
// it by hand (E: LootEvent, an interaction pickup) is never refused.
// Every walk-over pickup of such an item is refused, not only a tree's: the event names the receiver, the drop entity,
// the item, the amount and where it lies, and no origin. A drop the game spawns has no spawn serial; its template would
// take a Spawn.Inspect per event (a native call that allocates), and even then the loose wood, twig and resin pickups
// are not known to come from trees alone; matching drops to Auto Loot's own fells by place and time misses drops that
// roll away or are walked to after the receiver left and came back (Kiln asks again then).
// Kiln remembers a refusal until the receiver leaves the item's range and comes back: when the choice goes off for a
// player (or auto loot, smashing or felling does, or Loot corpses only comes on) and when their filter changes (settings,
// gather focus), what was held is asked again at once (Decisions.ReevaluatePickup through the reevaluate callback), so
// the game's next attempt follows the new rule.
// Tick thread only. Holds runs once per sampled walk-over pickup: no allocation, no throw, and with nobody's choice in
// effect nothing but the Any check.
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

internal sealed class PickupHold(Action<EntityId> reevaluate)
{
    // the players the choice is in effect for, with the filter it was last set with (a new filter: ask again)
    private readonly Dictionary<EntityId, (PlayerLoot Player, ItemFilter Filter)> _on = new();

    /// <summary>The choice is in effect for at least one player. False: the walk-over pickup handler does nothing.</summary>
    public bool Any => _on.Count > 0;

    /// <summary>The players it is in effect for.</summary>
    public int Count => _on.Count;

    /// <summary>Walk-over pickups refused since the world started: the counter log's pickupHeld=.</summary>
    public long Held { get; private set; }

    /// <summary>Times what was held for a player was asked again (the choice went off, or the filter changed).</summary>
    public long Released { get; private set; }

    /// <summary>The last refusal (for the rate-limited log line): the receiver, the item, why.</summary>
    public (EntityId Player, uint Item, ItemRefusal Why) Last { get; private set; }

    /// <summary>Whether the choice is in effect for <paramref name="player"/> (SmashStep passes it to Smash as
    /// cutSkipped, so a tree with a skipped item comes down only while its drops are held).</summary>
    public bool Covers(EntityId player) => _on.ContainsKey(player);

    /// <summary>Once per step per player (LootServer.SyncPickupHolds): whether the choice is in effect for them now
    /// (SmashRules.CutsSkippedTrees, once their own settings or the world's defaults apply). Going off, or a new filter
    /// while on, asks again about everything held for them.</summary>
    public void Set(PlayerLoot player, bool on)
    {
        var id = player.Entity;
        if (!on)
        {
            if (_on.Remove(id)) Reevaluate(id);
            return;
        }
        if (_on.TryGetValue(id, out var was))
        {
            if (ReferenceEquals(was.Player, player) && ReferenceEquals(was.Filter, player.Filter)) return;
            _on[id] = (player, player.Filter);
            Reevaluate(id);   // the skip list, the only list or the gather focus changed
            return;
        }
        _on[id] = (player, player.Filter);
    }

    /// <summary>The player left the world: nothing of theirs to ask again.</summary>
    public void Left(EntityId player) => _on.Remove(player);

    /// <summary>The mod unloads while the world may keep running: forget our choices before reopening every receiver's
    /// exposures. Another mod may still listen for pickups, so removing our subscription alone need not release them.</summary>
    public void ReleaseAll()
    {
        if (_on.Count == 0) return;
        var players = _on.Keys.ToArray();
        _on.Clear();
        foreach (var player in players) Reevaluate(player);
    }

    /// <summary>The world stops: every hold goes with it.</summary>
    public void Clear()
    {
        _on.Clear();
        Held = Released = 0;
        Last = default;
    }

    /// <summary>One walk-over pickup (ItemPickingUpEvent, Pre): true = refuse it (Cancel), so the item stays on the
    /// ground. Only for a receiver the choice is in effect for, and only an item their filter leaves (the loot loop's
    /// ItemFilter.Check: skip list, only list, gather focus); an item id of 0 (not known) is let through.</summary>
    public bool Holds(EntityId receiver, uint item)
    {
        if (_on.Count == 0 || item == 0 || !_on.TryGetValue(receiver, out var on)) return false;
        var why = on.Player.Filter.Check(item);
        if (why == ItemRefusal.None) return false;
        Held++;
        Last = (receiver, item, why);
        return true;
    }

    private void Reevaluate(EntityId player)
    {
        Released++;
        try { reevaluate(player); }
        catch (Exception) { }   // LootServer's callback logs; nothing here may fault the tick
    }

    /// <summary>The rate-limited kiln.log line about refused walk-over pickups: the last one and how many since the last
    /// line.</summary>
    public static string Line(EntityId player, string item, ItemRefusal why, long since) =>
        $"pickup: player {player}: {item} stays on the ground instead of flying to them ({WhyText(why)}; \"Trees with skipped " +
        $"items\" is Cut down, E still takes it); {since} walk-over pickup(s) kept on the ground since the last line";

    /// <summary>kiln.log at a world's first step and whenever it changes: whether walk-over pickups can be kept on the
    /// ground here (<paramref name="why"/>: the reason they cannot).</summary>
    public static string WorksLine(bool works, string? why) => works
        ? "walk-over pickups can be kept on the ground here: \"Trees with skipped items: Cut down\" works (skipped items no " +
          "longer fly to those who chose it)"
        : $"walk-over pickups cannot be kept on the ground here ({why ?? "no reason given"}): with \"Trees with skipped " +
          "items: Cut down\" chosen, a tree with a skipped item stays standing, as with Leave standing";

    private static string WhyText(ItemRefusal why) => why switch
    {
        ItemRefusal.Skipped => "on the skip list",
        ItemRefusal.NotListed => "not on the only list",
        ItemRefusal.NotFocus => "not the gather focus item",
        _ => "taken",
    };
}
