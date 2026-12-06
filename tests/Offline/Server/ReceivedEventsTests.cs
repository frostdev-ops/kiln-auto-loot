// SPDX-License-Identifier: MIT
// 0.2.21: Kiln 0.2.0-dev.32.11's items-received event, bound by reflection (written for the 0.2.0-dev.31.35 SDK, which
// has no such type). The binding is checked against a stand-in with 32.11's exact shape and, since 0.2.31, against this
// test host's Kiln 0.2.0-dev.32.24 (the minimum Kiln); on an older Kiln there is no event, nothing is subscribed and
// kiln.log says why. Which arrivals the rules take from it:
// gear picked up loose from the ground, nothing any mod gives (Loot Leveler's copies included).
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

/// <summary>Kiln 0.2.0-dev.32.11's ReceivedKind, code for code.</summary>
public enum StandInReceivedKind
{
    Unknown = 0,
    Inventory = 1,
    World = 2,
    Created = 3,
}

/// <summary>Kiln 0.2.0-dev.32.11's ItemsReceivedEvent, property for property (managed/services/Kiln.Items/ItemsReceived.cs
/// at the 32.11 release): the same names, types and order.</summary>
public sealed class StandInItemsReceivedEvent : KilnEvent
{
    public EntityId Player { get; init; }
    public ItemId Item { get; init; }
    public string DisplayName => "#" + Item.Value;
    public DisplayNameSource DisplayNameSource => default;
    public int Count { get; init; }
    public SlotId Slot { get; init; }
    public EntityId ItemEntity { get; init; }
    public ItemInstanceRef Ref { get; init; }
    public int? Level { get; init; }
    public ItemRarity? Rarity { get; init; }
    public StandInReceivedKind Kind { get; init; }
    public EntityId Source { get; init; }
    public bool Pickup { get; init; }
    public string? Mod { get; init; }
    public ulong Step { get; init; }
    public ItemInfo? Info => null;
}

/// <summary>Kiln 0.2.0-dev.32.11's Items.ReceivedEventsAvailable.</summary>
public static class StandInItems
{
    public static bool Now = true;
    public static bool ReceivedEventsAvailable => Now;
}

/// <summary>An event whose Ref is no ItemInstanceRef: not 32.11's shape.</summary>
public sealed class WrongShapeReceivedEvent : KilnEvent
{
    public EntityId Player { get; init; }
    public EntityId ItemEntity { get; init; }
    public ulong Ref { get; init; }
    public StandInReceivedKind Kind { get; init; }
    public EntityId Source { get; init; }
    public bool Pickup { get; init; }
    public string? Mod { get; init; }
    public ulong Step { get; init; }
}

public sealed class ReceivedEventsTests
{
    private static readonly EntityId Player = new(1), Loose = new(4242);

    private static StandInItemsReceivedEvent Event(uint entity = 500, ulong stamp = 7, StandInReceivedKind kind = StandInReceivedKind.World,
        string? mod = null, ulong step = 1234) => new()
    {
        Player = Player,
        Item = new ItemId(9),
        Count = 1,
        Slot = new SlotId(0x3_0000_0500),
        ItemEntity = new EntityId(entity),
        Ref = stamp == 0 ? ItemInstanceRef.None : new ItemInstanceRef(new EntityRef(new EntityId(entity), stamp), new ItemId(9)),
        Level = 25,
        Rarity = ItemRarity.Rare,
        Kind = kind,
        Source = Loose,
        Pickup = true,
        Mod = mod,
        Step = step,
    };

    private static ReceivedItem Item(ReceivedFrom kind = ReceivedFrom.World, string? mod = null, uint entity = 500, ulong stamp = 7) =>
        new(Player, new ItemKey(new EntityId(entity), stamp), kind, Loose, true, mod, 1234);

    // ---------------------------------------------------------------- the binding

    [Fact]
    public void The_binding_reads_an_event_of_32_11_s_exact_shape()
    {
        var b = ReceivedEvents.Bind(typeof(StandInItemsReceivedEvent), typeof(StandInItems));
        Assert.NotNull(b);
        Assert.Equal(typeof(StandInItemsReceivedEvent), b.Event);
        var r = b.Read(Event(mod: "loot-leveler", kind: StandInReceivedKind.Created));
        Assert.Equal(new ReceivedItem(Player, new ItemKey(new EntityId(500), 7), ReceivedFrom.Created, Loose, true, "loot-leveler", 1234), r);
        Assert.Equal(ReceivedFrom.World, b.Read(Event()).Kind);
        Assert.Equal(ReceivedFrom.Inventory, b.Read(Event(kind: StandInReceivedKind.Inventory)).Kind);
        Assert.Equal(ReceivedFrom.Unknown, b.Read(Event(kind: (StandInReceivedKind)9)).Kind);   // a code added later
        Assert.Equal(0ul, b.Read(Event(stamp: 0)).Item.Stamp);                                    // ItemInstanceRef.None
    }

    [Fact]
    public void The_binding_asks_Kiln_live_whether_the_event_runs()
    {
        var b = ReceivedEvents.Bind(typeof(StandInItemsReceivedEvent), typeof(StandInItems));
        try
        {
            StandInItems.Now = true;
            Assert.True(ReceivedEvents.Ready(b));
            StandInItems.Now = false;
            Assert.False(ReceivedEvents.Ready(b));
        }
        finally { StandInItems.Now = true; }
        Assert.False(ReceivedEvents.Ready(null));
    }

    [Fact]
    public void A_different_shape_or_no_event_binds_nothing()
    {
        Assert.Null(ReceivedEvents.Bind(null, typeof(StandInItems)));                                    // Kiln 32.10 or older
        Assert.Null(ReceivedEvents.Bind(typeof(WrongShapeReceivedEvent), typeof(StandInItems)));
        Assert.Null(ReceivedEvents.Bind(typeof(StandInItemsReceivedEvent), typeof(ReceivedEventsTests)));   // no ReceivedEventsAvailable
        Assert.Null(ReceivedEvents.Bind(typeof(string), typeof(StandInItems)));                          // no KilnEvent
    }

    [Fact]
    public void A_subscription_through_the_bound_type_gets_each_event_read()
    {
        var b = ReceivedEvents.Bind(typeof(StandInItemsReceivedEvent), typeof(StandInItems))!;
        var got = new List<ReceivedItem>();
        using var kiln = new KilnHarness();                                                             // Kiln's bus on its tick thread
        kiln.Run(() =>
        {
            using (ReceivedEvents.On(b, got.Add))
                Events.Post(Event(mod: "loot-leveler"));
            Events.Post(Event(entity: 501));                                                            // after Dispose: nothing
        });
        Assert.Equal([new ReceivedItem(Player, new ItemKey(new EntityId(500), 7), ReceivedFrom.World, Loose, true, "loot-leveler", 1234)], got);
    }

    [Fact]
    public void Kiln_32_24_s_event_binds_and_without_it_nothing_is_subscribed_and_kiln_log_says_why()
    {
        // 0.2.31: this test host runs Kiln 0.2.0-dev.32.24, the minimum Kiln: its ItemsReceivedEvent has 32.11's shape
        Assert.True(ReceivedEvents.Installed);
        Assert.Same(typeof(ItemsReceivedEvent), ReceivedEvents.Bind(typeof(ItemsReceivedEvent), typeof(Items))!.Event);
        // an older Kiln: no event type, nothing bound, never ready
        Assert.Null(ReceivedEvents.Bind(null, typeof(Items)));
        Assert.False(ReceivedEvents.Ready(null));
        var off = ReceivedEvents.Line(false, false, null);
        Assert.StartsWith("items received: off (Kiln 0.2.0-dev.32.11 or newer has the event)", off);
        Assert.Contains("leave gear picked up loose from the ground to the player", off);
        Assert.Contains("could not subscribe: refused", ReceivedEvents.Line(true, false, "refused"));
        Assert.StartsWith("items received: on (items.received)", ReceivedEvents.Line(true, true, null));
    }

    /// <summary>Kiln 0.2.0-dev.32.24's own ItemsReceivedEvent (its constructor is Kiln's: reached by reflection, every
    /// parameter this test does not name at its default).</summary>
    private static ItemsReceivedEvent RealEvent(uint entity = 500, ulong stamp = 7, ReceivedKind kind = ReceivedKind.World,
        string? mod = null, ulong step = 1234)
    {
        var values = new Dictionary<string, object?>
        {
            ["player"] = Player, ["item"] = new ItemId(9), ["count"] = 1, ["slot"] = new SlotId(0x3_0000_0500),
            ["itemEntity"] = new EntityId(entity),
            ["itemRef"] = stamp == 0 ? ItemInstanceRef.None : new ItemInstanceRef(new EntityRef(new EntityId(entity), stamp), new ItemId(9)),
            ["level"] = 25, ["rarity"] = ItemRarity.Rare, ["kind"] = kind, ["source"] = Loose, ["pickup"] = true, ["mod"] = mod,
            ["step"] = step,
        };
        var ctor = typeof(ItemsReceivedEvent).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .Single();
        var args = ctor.GetParameters().Select(p => values.TryGetValue(p.Name!, out var v) ? v
            : p.HasDefaultValue ? p.DefaultValue
            : throw new InvalidOperationException($"ItemsReceivedEvent's parameter {p.Name} is new to this test")).ToArray();
        return (ItemsReceivedEvent)ctor.Invoke(args);
    }

    [Fact]
    public void Kiln_32_24_s_own_event_reads_as_the_rules_expect()
    {
        // 0.2.31: the binding reads the minimum Kiln's real event, not only a stand-in of its shape
        var b = ReceivedEvents.Bind(typeof(ItemsReceivedEvent), typeof(Items))!;
        Assert.Equal(new ReceivedItem(Player, new ItemKey(new EntityId(500), 7), ReceivedFrom.World, Loose, true, null, 1234), b.Read(RealEvent()));
        Assert.Equal(new ReceivedItem(Player, new ItemKey(new EntityId(500), 7), ReceivedFrom.Created, Loose, true, "loot-leveler", 1234),
            b.Read(RealEvent(kind: ReceivedKind.Created, mod: "loot-leveler")));
        Assert.Equal(ReceivedFrom.Inventory, b.Read(RealEvent(kind: ReceivedKind.Inventory)).Kind);
        Assert.Equal(ReceivedFrom.Unknown, b.Read(RealEvent(kind: (ReceivedKind)9)).Kind);   // a code added later
        Assert.Equal(0ul, b.Read(RealEvent(stamp: 0)).Item.Stamp);                           // ItemInstanceRef.None
        // ReceivedFrom is Kiln's ReceivedKind, code for code
        foreach (var k in Enum.GetValues<ReceivedKind>().Where(k => (int)k <= (int)ReceivedFrom.Created))
            Assert.Equal(k.ToString(), ((ReceivedFrom)(int)k).ToString());
        Assert.Equal("pickup", ReceivedEvents.How(b.Read(RealEvent())));

        // and through the subscription a world's start makes (ReceivedEvents.On, the bound type)
        var got = new List<ReceivedItem>();
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            using (ReceivedEvents.On(got.Add))
                Events.Post(RealEvent(entity: 501));
            Events.Post(RealEvent(entity: 502));   // after Dispose: nothing
        });
        Assert.Equal([new ReceivedItem(Player, new ItemKey(new EntityId(501), 7), ReceivedFrom.World, Loose, true, null, 1234)], got);
    }

    // ---------------------------------------------------------------- which arrivals the rules take

    [Fact]
    public void A_piece_picked_up_loose_from_the_ground_is_a_pickup()
    {
        // the game made it from the loose item it names and sent its pickup notice: its own pickup
        Assert.Equal("pickup", ReceivedEvents.How(Item(ReceivedFrom.World)));
        // the game named a source but sent no pickup notice: not its pickup
        Assert.Null(ReceivedEvents.How(Item(ReceivedFrom.World) with { Pickup = false }));
    }

    [Fact]
    public void A_pickup_that_names_no_loose_item_is_never_ruled()
    {
        // Kiln says World only with the entity the game made the item from; without one nothing proves a pickup
        Assert.Null(ReceivedEvents.How(Item(ReceivedFrom.World) with { Source = EntityId.None }));
    }

    [Theory]
    [InlineData(ReceivedFrom.Created)]
    [InlineData(ReceivedFrom.Inventory)]
    [InlineData(ReceivedFrom.World)]
    [InlineData(ReceivedFrom.Unknown)]
    public void What_Loot_Leveler_hands_over_is_never_ruled_whatever_its_kind(ReceivedFrom kind)
    {
        // its give says who gave the copy, not which looted piece it replaced: left until Kiln links the two
        Assert.Null(ReceivedEvents.How(Item(kind, "loot-leveler")));
        Assert.Null(ReceivedEvents.How(Item(kind, "loot-leveler") with { Pickup = false }));
    }

    [Theory]
    [InlineData("some-other-mod", ReceivedFrom.Created)]
    [InlineData("some-other-mod", ReceivedFrom.World)]
    [InlineData("kiln", ReceivedFrom.Created)]                 // Kiln's own work
    [InlineData("kiln-auto-loot", ReceivedFrom.Inventory)]     // Auto Loot's own move: its result names the gear
    public void Gear_any_other_mod_gives_is_never_ruled(string mod, ReceivedFrom kind)
    {
        Assert.Null(ReceivedEvents.How(Item(kind, mod)));
    }

    [Theory]
    [InlineData(ReceivedFrom.Inventory)]   // out of a chest, a corpse, another player: the move results and the watch
    [InlineData(ReceivedFrom.Created)]     // crafting, a reward
    [InlineData(ReceivedFrom.Unknown)]
    public void Other_arrivals_the_game_makes_are_left_to_the_other_ways(ReceivedFrom kind)
    {
        Assert.Null(ReceivedEvents.How(Item(kind)));
    }

    [Fact]
    public void A_plain_stack_or_an_item_with_no_stamp_is_never_ruled()
    {
        Assert.Null(ReceivedEvents.How(Item(entity: 0)));
        Assert.Null(ReceivedEvents.How(Item(stamp: 0)));
        Assert.Null(ReceivedEvents.How(Item(mod: "loot-leveler", stamp: 0)));
        Assert.Null(ReceivedEvents.How(Item() with { Player = new EntityId(5000) }));   // no player
    }

    // ---------------------------------------------------------------- who made the loose item

    [Fact]
    public void Only_Kiln_names_a_loose_item_the_game_s_and_a_mod_s_spawn_never_is()
    {
        var spawns = new ModSpawns(new FakeClock());
        var kilnSaysGame = Item() with { Origin = LooseSource.Game };                                    // the field Kiln is asked for
        Assert.Equal(LooseSource.Game, ReceivedEvents.SourceOf(kilnSaysGame, spawns));
        spawns.Add(Loose);                                                                              // EntitySpawnedEvent
        Assert.Equal(LooseSource.Mod, ReceivedEvents.SourceOf(kilnSaysGame, spawns));
        Assert.Equal(LooseSource.Mod, ReceivedEvents.SourceOf(Item(), spawns));
        Assert.Equal(LooseSource.Unknown, ReceivedEvents.SourceOf(kilnSaysGame with { Source = EntityId.None }, spawns));
    }

    [Fact]
    public void A_loose_item_nothing_names_the_maker_of_is_never_the_game_s()
    {
        // 32.11's event has no origin: what Kiln's spawns do not list (another loader, Kiln's EMF adapter spawning with
        // NO_TRACK, Kiln's native spawn table absent and Spawn.Tracked empty) is unknown, never the game's
        Assert.Equal(LooseSource.Unknown, ReceivedEvents.SourceOf(Item(), null));
        Assert.Equal(LooseSource.Unknown, ReceivedEvents.SourceOf(Item(), new ModSpawns(new FakeClock())));
        Assert.Equal(LooseSource.Unknown, ReceivedEvents.Bind(typeof(StandInItemsReceivedEvent), typeof(StandInItems))!.Read(Event()).Origin);
    }

    [Fact]
    public void A_spawn_is_forgotten_only_once_it_was_gone_for_a_while()
    {
        var clock = new FakeClock { NowMs = 1_000 };
        var spawns = new ModSpawns(clock);
        spawns.Add(Loose);
        var exists = (bool?)true;
        spawns.Sweep(_ => exists, 8);
        Assert.True(spawns.Knows(Loose));
        exists = false;                                                                                 // picked up: gone
        spawns.Sweep(_ => exists, 8);
        clock.NowMs += ModSpawns.KeepGoneMs - 1;
        spawns.Sweep(_ => exists, 8);
        Assert.True(spawns.Knows(Loose));                                          // its pickup's event may come late
        exists = null;                                                                                  // Kiln cannot tell: kept
        clock.NowMs += 10;
        spawns.Sweep(_ => exists, 8);
        Assert.Equal(1, spawns.Count);
        exists = false;
        spawns.Sweep(_ => exists, 8);                                                                   // gone again: the wait starts over
        clock.NowMs += ModSpawns.KeepGoneMs;
        spawns.Sweep(_ => exists, 8);
        Assert.Equal(0, spawns.Count);
        Assert.False(spawns.Knows(Loose));
    }
}
