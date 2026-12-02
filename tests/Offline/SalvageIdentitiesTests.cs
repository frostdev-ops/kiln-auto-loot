// SPDX-License-Identifier: MIT
// 0.2.21 review: what the salvage intake remembers of an item (first seen carried, ruled, through already) lasts exactly
// as long as the item: it ends when the item is known to be gone (salvaged here, Kiln says it no longer exists or its id
// names another item, or its id is seen carried with a newer stamp), never because it got old. A sighting in an event's
// own step rejects the event, and an item that went through once never comes in again.
using Kiln;
using KilnAutoLoot.Core;
using Xunit;

namespace KilnAutoLoot.Offline;

public sealed class SalvageIdentitiesTests
{
    private static ItemKey K(uint entity, ulong stamp) => new(new EntityId(entity), stamp);

    [Fact]
    public void A_sighting_in_the_event_s_step_or_before_rejects_it()
    {
        var s = new SalvageIdentities();
        s.Saw([K(500, 1)], 10);
        Assert.True(s.HeldBefore(K(500, 1), 10));
        Assert.True(s.HeldBefore(K(500, 1), 11));
        Assert.False(s.HeldBefore(K(500, 1), 9));
        s.Saw([K(500, 1)], 3);                                     // a later read: the first sighting stays
        Assert.False(s.HeldBefore(K(500, 1), 9));
    }

    [Fact]
    public void An_id_seen_carried_with_a_newer_stamp_ends_the_earlier_item()
    {
        var s = new SalvageIdentities();
        s.Saw([K(500, 1), K(501, 1)], 10);
        s.Rule(K(500, 1));
        s.Saw([K(500, 2)], 30);                                    // id 500 names a new item: the first is gone
        Assert.Equal(2, s.Count);
        Assert.False(s.IsRuled(K(500, 1)));
        Assert.True(s.HeldBefore(K(500, 2), 30));
        Assert.False(s.HeldBefore(K(500, 2), 29));
        Assert.True(s.HeldBefore(K(501, 1), 30));
    }

    [Fact]
    public void A_salvaged_item_is_forgotten_and_no_other_is()
    {
        var s = new SalvageIdentities();
        s.Saw([K(500, 1)], 10);
        s.Gone(K(500, 2));                                         // another item with that id: nothing
        Assert.True(s.HeldBefore(K(500, 1), 10));
        s.Gone(K(500, 1));
        Assert.Equal(0, s.Count);
    }

    [Fact]
    public void An_item_goes_through_once()
    {
        var s = new SalvageIdentities();
        Assert.False(s.IsDone(K(500, 1)));
        Assert.True(s.Rule(K(500, 1)));
        Assert.False(s.Rule(K(500, 1)));
        Assert.True(s.IsDone(K(500, 1)));
        s.Consumed(K(600, 1));                                     // settled or left, ruled or not
        Assert.True(s.IsDone(K(600, 1)));
        Assert.False(s.IsRuled(K(600, 1)));
        Assert.True(s.Rule(K(600, 1)));                            // the rules may still take it once
        Assert.False(s.IsDone(K(600, 2)));                         // a new item on that id is another item
    }

    [Fact]
    public void The_sweep_forgets_only_items_Kiln_says_are_gone()
    {
        var s = new SalvageIdentities();
        s.Saw([K(500, 1), K(501, 1), K(502, 1)], 10);
        s.Rule(K(503, 1));
        bool? Alive(ItemKey k) => k.Entity.Value switch { 500 => true, 501 => null, _ => false };   // 501: cannot tell
        for (var i = 0; i < 100; i++) s.Sweep(Alive, 3);
        Assert.Equal(2, s.Count);
        Assert.True(s.HeldBefore(K(500, 1), 10));                  // alive: kept however long
        Assert.True(s.HeldBefore(K(501, 1), 10));                  // unknown: kept
        Assert.False(s.IsDone(K(503, 1)));
    }

    [Fact]
    public void Monotonic_ids_destroyed_outside_stay_bounded()
    {
        var s = new SalvageIdentities();
        var alive = new HashSet<ItemKey>();
        uint next = 1024;
        for (var i = 0; i < 10_000; i++)
        {
            var k = K(next++, 1);
            alive.Add(k);
            s.Saw([k], (ulong)i);
            if (i % 3 == 0) s.Rule(k); else s.Consumed(k);
            alive.Remove(k);                                       // trashed, eaten by another mod, or unloaded
            s.Sweep(x => alive.Contains(x), 4);
            Assert.True(s.Count <= 8, $"{s.Count} remembered at {i}");
        }
    }

    [Fact]
    public void The_mark_parts_sightings_before_a_send_from_those_the_move_brought()
    {
        var s = new SalvageIdentities();
        s.Saw([K(900, 1)], 10);                                    // the player's own sword
        var sent = s.Mark;                                         // a move goes out, in step 10
        s.Entered(K(500, 1), 10);                                  // its own event: the same step, after the send
        s.Saw([K(500, 1), K(900, 1)], 10);
        Assert.True(s.SeenBy(K(900, 1), sent));
        Assert.False(s.SeenBy(K(500, 1), sent));
        Assert.True(s.SeenBy(K(500, 1), s.Mark));
        Assert.False(s.SeenBy(K(600, 1), ulong.MaxValue));         // never seen
        s.Rule(K(700, 1));                                         // ruled is no sighting
        Assert.False(s.SeenCarried(K(700, 1)));
    }

    // ---------------------------------------------------------------- ground loot a rule may salvage

    private static readonly EntityId A = new(1), B = new(2);

    [Fact]
    public void Ground_loot_is_its_player_s_until_something_else_happens_to_it_and_then_never_again()
    {
        var s = new SalvageIdentities();
        Assert.True(s.Ground(K(500, 1), A));
        Assert.True(s.IsGround(K(500, 1), A));
        Assert.False(s.IsGround(K(500, 1), B));
        Assert.False(s.IsGround(K(500, 2), A));                    // another item on the same id
        Assert.Equal(A, s.GroundOf(K(500, 1)));
        Assert.Equal([K(500, 1)], s.GroundBy(A));
        s.NotGround(K(500, 1));
        Assert.False(s.IsGround(K(500, 1), A));
        Assert.Null(s.GroundOf(K(500, 1)));
        Assert.Empty(s.GroundBy(A));
        Assert.False(s.Ground(K(500, 1), A));                      // for good
        Assert.False(s.IsGround(K(500, 1), A));
    }

    [Fact]
    public void An_item_seen_elsewhere_before_its_pickup_event_never_becomes_ground_loot()
    {
        var s = new SalvageIdentities();
        s.NotGround(K(500, 1));
        Assert.False(s.Ground(K(500, 1), A));
        Assert.True(s.Ground(K(501, 1), A));
    }

    [Fact]
    public void Ground_loot_ends_with_the_item()
    {
        var s = new SalvageIdentities();
        s.Ground(K(500, 1), A);
        s.Ground(K(501, 1), A);
        s.Gone(K(500, 1));                                         // salvaged
        s.Saw([K(501, 2)], 30);                                    // id 501 names a new item now
        Assert.Empty(s.GroundBy(A));
        Assert.False(s.Ground(K(0, 1), A));                         // no item entity: never
    }
}
