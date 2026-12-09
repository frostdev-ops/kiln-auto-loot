// SPDX-License-Identifier: MIT
// 0.2.25 (IamSky009's idea): "Trees with skipped items: Cut down, leave skipped items on the ground".
// A tree Auto Loot brings down drops what it gives as loose pickups 2-5 m away (lab 2026-12-03,
// dev32/out/autoloot-0224/fellground-lab), and the game collects loose pickups near a player by itself: that, not the
// felling, is what put skipped wood in the bag. While a player has the choice in effect (SmashRules.CutsSkippedTrees),
// the game's own collection of every item that player's filter leaves, by the loot loop's own rule (ItemFilter.Check:
// the skip list, the only list, the gather focus), is refused, so it stays on the ground. Taking it by hand (E) is never
// refused. The game collects in two ways (static reading of client 27093864 and server 27094742), both refused:
// - 0.2.29, the one tree drops take: the game's "auto-collect loose loot" option (read on the server from the player's
//   input), or the area-loot key held. The player's action sequence pulls a drop within 1.75 m (3.5 m with the key) and
//   at 0.5 m sends a LootInteractionEvent with offer 0 and bypassInteraction set; Kiln posts it as a LootEvent
//   (GameCollects) that LootServer.OnLoot cancels. An E press always names its offer and never sets bypassInteraction;
//   loots a mod sends are Injected. The game sends it again every step while the drop is that close (refused again, no
//   memory). A refusal leaves the drop pulled: it followed the player in a pile (0.2.30: PullHold now stops the pull
//   before it starts, and the refusal stays as the fallback). Tree drops carry an interaction offer, so
//   the walk-over program below never sees them: 0.2.25-0.2.28 held them there only, and nothing was ever held.
// - the walk-over program (loot_pickup_in_range: drops without an interaction offer): Kiln's ItemPickingUpEvent
//   (kiln.decisions, events.pickup), canceled the same way.
// Every walk-over pickup of such an item is refused, not only a tree's: the event names the receiver, the drop entity,
// the item, the amount and where it lies, and no origin. A drop the game spawns has no spawn serial; its template would
// take a Spawn.Inspect per event (a native call that allocates), and even then the loose wood, twig and resin pickups
// are not known to come from trees alone; matching drops to Auto Loot's own fells by place and time misses drops that
// roll away or are walked to after the receiver left and came back (Kiln asks again then).
// Kiln remembers a refusal until the receiver leaves the item's range and comes back: when the choice goes off for a
// player (or auto loot, smashing or felling does, or Loot corpses only comes on) and when their filter changes (settings,
// gather focus), what was held is asked again at once (Decisions.ReevaluatePickup through the reevaluate callback), so
// the game's next attempt follows the new rule.
// Tick thread only. Holds runs once per sampled walk-over pickup or collected drop: no allocation, no throw, and with
// nobody's choice in effect nothing but the Any check.
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

internal sealed class PickupHold(Action<EntityId> reevaluate, Func<WorldPosition, bool>? inAltarBase = null)
{
    // the players the choice is in effect for, with the filter it was last set with (a new filter or base rule: ask again)
    private readonly Dictionary<EntityId, (PlayerLoot Player, ItemFilter Filter, bool LootSkippedInBase)> _on = new();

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
            if (ReferenceEquals(was.Player, player) && ReferenceEquals(was.Filter, player.Filter) &&
                was.LootSkippedInBase == player.Settings.LootSkippedInBase) return;
            _on[id] = (player, player.Filter, player.Settings.LootSkippedInBase);
            Reevaluate(id);   // the skip list, the only list, the gather focus or LootSkippedInBase changed
            return;
        }
        _on[id] = (player, player.Filter, player.Settings.LootSkippedInBase);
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

    /// <summary>A LootEvent that is the game's own collection of a loose drop near a player (0.2.29): the action
    /// sequence's LootInteractionEvent with offer 0 and bypassInteraction set, not sent by a mod. An E press (the
    /// interaction's game event) always carries its offer id and leaves bypassInteraction clear.</summary>
    public static bool GameCollects(bool injected, bool byPlayer, uint offerId, bool bypassInteraction) =>
        !injected && byPlayer && offerId == 0 && bypassInteraction;

    /// <summary>True when the drop's position may let a skipped item through (<see cref="PersonalSettings.LootSkippedInBase"/>
    /// is on for <paramref name="receiver"/> and the skip list alone refuses <paramref name="item"/>).</summary>
    public bool MayAllowInBase(EntityId receiver, uint item) =>
        item != 0 && inAltarBase is not null && _on.TryGetValue(receiver, out var on) &&
        on.Player.Settings.LootSkippedInBase && on.Player.Filter.Check(item) == ItemRefusal.Skipped;

    /// <summary>One walk-over pickup (ItemPickingUpEvent, Pre) or collected drop (a LootEvent that
    /// <see cref="GameCollects"/>, Pre): true = refuse it (Cancel), so the item stays on the
    /// ground. Only for a receiver the choice is in effect for, and only an item their filter leaves (the loot loop's
    /// ItemFilter.Check: skip list, only list, gather focus); when <see cref="PersonalSettings.LootSkippedInBase"/> is on
    /// and <paramref name="at"/> lies inside an active Flame Altar build zone, skip-list items are allowed through. An
    /// item id of 0 (not known) is let through.</summary>
    public bool Holds(EntityId receiver, uint item, WorldPosition? at = null)
    {
        if (_on.Count == 0 || item == 0 || !_on.TryGetValue(receiver, out var on)) return false;
        var why = Check(on.Player, item, at);
        if (why == ItemRefusal.None) return false;
        Held++;
        Last = (receiver, item, why);
        return true;
    }

    /// <summary>Whether <paramref name="receiver"/>'s filter leaves <paramref name="item"/> while the choice is in effect
    /// for them: <see cref="Holds"/> without counting (PullHold asks it each step for drops the game pulls, and again for
    /// those it keeps in place). An item id of 0 (not known) is not left.</summary>
    public bool Leaves(EntityId receiver, uint item, WorldPosition? at = null) =>
        item != 0 && _on.TryGetValue(receiver, out var on) && Check(on.Player, item, at) != ItemRefusal.None;

    private ItemRefusal Check(PlayerLoot player, uint item, WorldPosition? at)
    {
        var why = player.Filter.Check(item);
        if (why == ItemRefusal.Skipped && player.Settings.LootSkippedInBase && at is { } pos && inAltarBase?.Invoke(pos) == true)
            return ItemRefusal.None;
        return why;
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
