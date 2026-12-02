// SPDX-License-Identifier: MIT
// 0.2.21 review: what players were seen carrying lasts as long as the item, not the session: it ends when the item is
// known to be gone (salvaged, or its entity id now names a newer item), so it stays bounded by the items alive, and a
// sighting in an event's own step rejects the event.
using Kiln;
using KilnAutoLoot.Core;
using Xunit;

namespace KilnAutoLoot.Offline;

public sealed class SalvageSightingsTests
{
    private static ItemKey K(uint entity, ulong stamp) => new(new EntityId(entity), stamp);

    [Fact]
    public void A_sighting_in_the_event_s_step_or_before_rejects_it()
    {
        var s = new SalvageSightings();
        s.Saw([K(500, 1)], 10);
        Assert.True(s.HeldBefore(K(500, 1), 10));
        Assert.True(s.HeldBefore(K(500, 1), 11));
        Assert.False(s.HeldBefore(K(500, 1), 9));
        s.Saw([K(500, 1)], 3);                                     // a later read: the first sighting stays
        Assert.False(s.HeldBefore(K(500, 1), 9));
    }

    [Fact]
    public void A_reused_entity_id_ends_the_earlier_item_s_history()
    {
        var s = new SalvageSightings();
        s.Saw([K(500, 1), K(501, 1)], 10);
        s.Saw([K(500, 2)], 30);                                    // id 500 names a new item: the first is gone
        Assert.Equal(2, s.Count);
        Assert.True(s.HeldBefore(K(500, 2), 30));
        Assert.False(s.HeldBefore(K(500, 2), 29));
        Assert.True(s.HeldBefore(K(501, 1), 30));
    }

    [Fact]
    public void A_salvaged_item_s_history_ends_and_no_other_does()
    {
        var s = new SalvageSightings();
        s.Saw([K(500, 1)], 10);
        s.Destroyed(K(500, 2));                                    // another item with that id: nothing
        Assert.True(s.HeldBefore(K(500, 1), 10));
        s.Destroyed(K(500, 1));
        Assert.Equal(0, s.Count);
    }

    [Fact]
    public void A_long_session_remembers_only_the_items_alive()
    {
        var s = new SalvageSightings();
        for (var i = 1; i <= 10_000; i++) s.Saw([K(500 + (uint)(i % 50), (ulong)i)], (ulong)i);   // ids freed and reused
        Assert.Equal(50, s.Count);
    }
}
