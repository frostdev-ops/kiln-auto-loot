// SPDX-License-Identifier: MIT
// New world gear waits a moment before the salvage rules look at it, as another mod may still change it (Loot Leveler
// raises looted gear to the player's level right after it lands). Since 0.2.21 the rules then take only the very item
// that arrived, by entity and stamp: a copy that replaced it, or an item that got its id, is never taken for it. Each
// arrival keeps where it came from: only gear from the ground may be salvaged by a rule.
using Kiln;
using KilnAutoLoot.Core;
using Xunit;

namespace KilnAutoLoot.Offline;

public sealed class SalvageSettleTests
{
    private static readonly EntityId Player = new(1), Other = new(2);
    private static ItemKey K(uint id, ulong stamp = 1) => new(new EntityId(id), stamp);
    private const SalvageOrigin Chest = SalvageOrigin.Container, Ground = SalvageOrigin.Ground;

    [Fact]
    public void Gear_that_stays_waits_for_the_settle_time_then_goes_to_the_rules_once()
    {
        var clock = new FakeClock();
        var s = new SalvageSettle(clock);
        s.Arrived(Player, K(20), "auto loot", Chest);
        s.Arrived(Player, K(20), "loot", Chest);                        // the same item again: still one arrival
        Assert.True(s.Waiting(Player, K(20)));
        clock.NowMs += SalvageSettle.SettleMs - 1;
        Assert.Empty(s.Poll(Player, [K(10), K(20)]));
        clock.NowMs += 1;
        Assert.Equal([new SalvageSettle.Due(Player, K(20), "auto loot", false, Chest)], s.Poll(Player, [K(10), K(20)]));
        Assert.Empty(s.Poll(Player, [K(10), K(20)]));
        Assert.False(s.Pending(Player));
    }

    [Fact]
    public void Gear_that_left_before_it_settled_is_left_and_nothing_takes_its_place()
    {
        var clock = new FakeClock();
        var s = new SalvageSettle(clock);
        s.Arrived(Player, K(20), "auto loot", Chest);
        clock.NowMs += SalvageSettle.SettleMs;
        // the sword is gone; a copy of it (Loot Leveler) or the player's own sword is there: neither is taken
        Assert.Equal([new SalvageSettle.Due(Player, K(20), "auto loot", true, Chest)], s.Poll(Player, [K(10), K(21)]));
        Assert.False(s.Pending(Player));
    }

    [Fact]
    public void An_item_that_got_the_id_of_waiting_gear_is_not_that_gear()
    {
        var clock = new FakeClock();
        var s = new SalvageSettle(clock);
        s.Arrived(Player, K(20, stamp: 1), "auto loot", Chest);
        clock.NowMs += SalvageSettle.SettleMs;
        // the looted sword went; a crafted ring got its id 20 with a new stamp
        Assert.Equal([new SalvageSettle.Due(Player, K(20, 1), "auto loot", true, Chest)], s.Poll(Player, [K(20, stamp: 2)]));
    }

    [Fact]
    public void Each_arrival_waits_on_its_own_and_players_are_apart()
    {
        var clock = new FakeClock();
        var s = new SalvageSettle(clock);
        s.Arrived(Player, K(20), "auto loot", Chest);
        clock.NowMs += 1400;
        s.Arrived(Player, K(30), "looted", Chest);                      // another piece, a moment later
        s.Arrived(Other, K(40), "auto loot", Chest);
        clock.NowMs += 100;                                      // 1500: the first piece's settle time
        Assert.Equal([new SalvageSettle.Due(Player, K(20), "auto loot", false, Chest)], s.Poll(Player, [K(20), K(30)]));
        Assert.Empty(s.Poll(Other, [K(40)]));                    // its own time
        clock.NowMs += SalvageSettle.SettleMs - 101;            // 1 ms before its own settle time (2900)
        Assert.Empty(s.Poll(Player, [K(20), K(30)]));
        clock.NowMs += 1;
        Assert.Equal([new SalvageSettle.Due(Player, K(30), "looted", false, Chest)], s.Poll(Player, [K(20), K(30)]));
        Assert.Equal([Other], s.Players);
        s.Forget(Other);
        Assert.Empty(s.Players);
    }

    [Fact]
    public void A_piece_one_way_names_out_of_a_chest_stays_chest_gear_whichever_way_came_first()
    {
        // salvage destroys items: when any way says the piece came out of a chest or corpse, a rule only marks it
        var clock = new FakeClock();
        var s = new SalvageSettle(clock);
        s.Arrived(Player, K(20), "pickup", Ground);
        s.Arrived(Player, K(20), "auto loot", Chest);
        s.Arrived(Player, K(30), "auto loot", Chest);
        s.Arrived(Player, K(30), "pickup", Ground);
        s.Arrived(Player, K(40), "pickup", Ground);              // from the ground only
        clock.NowMs += SalvageSettle.SettleMs;
        Assert.Equal([new SalvageSettle.Due(Player, K(20), "pickup", false, Chest), new SalvageSettle.Due(Player, K(30), "auto loot", false, Chest),
            new SalvageSettle.Due(Player, K(40), "pickup", false, Ground)], s.Poll(Player, [K(20), K(30), K(40)]));
    }
}
