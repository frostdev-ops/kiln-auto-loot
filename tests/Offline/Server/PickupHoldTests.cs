// SPDX-License-Identifier: MIT
// 0.2.25 (IamSky009's idea): "Trees with skipped items: Cut down, leave skipped items on the ground". PickupHold refuses
// the game's walk-over pickup (Kiln's ItemPickingUpEvent) of what a player's filter leaves, by the loot loop's rule, for
// the players the choice is in effect for, and asks Kiln again when it goes off or the filter changes. The setting itself:
// default, limits, the network and profile JSON, the window.
using Kiln;
using KilnAutoLoot.Client;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Offline.LootServerTests;
using KilnAutoLoot.Server;
using Xunit;
using Texts = KilnAutoLoot.Core.Texts;

namespace KilnAutoLoot.Offline.Server;

public sealed class PickupHoldTests
{
    private const uint Logs = 722268629, Twigs = 1798662696, Resin = 4109728689;

    private readonly List<EntityId> _asked = [];
    private readonly PickupHold _hold;

    public PickupHoldTests() => _hold = new PickupHold(_asked.Add);

    private static ItemFilter Filter(FilterMode mode = FilterMode.Skip, uint[]? skip = null, uint[]? only = null, uint focus = 0) =>
        new(mode, new IgnoreList("", ItemTable.Empty()).WithIds(skip ?? []),
            new IgnoreList("", ItemTable.Empty()).WithIds(only ?? []), focus);

    private static PlayerLoot Player(uint id, ItemFilter filter) => new(new EntityId(id), new FakeClock()) { Filter = filter };

    [Fact]
    public void With_the_choice_in_effect_for_nobody_nothing_is_held_and_nothing_is_asked_again()
    {
        var p = Player(16, Filter(skip: [Logs, Twigs]));
        Assert.False(_hold.Any);
        Assert.False(_hold.Holds(p.Entity, Logs));
        _hold.Set(p, on: false);   // a player who never had it: nothing to ask again
        _hold.Set(p, on: false);
        Assert.False(_hold.Any);
        Assert.False(_hold.Covers(p.Entity));
        Assert.False(_hold.Holds(p.Entity, Logs));
        Assert.Empty(_asked);
        Assert.Equal(0, _hold.Held);
    }

    [Fact]
    public void Skipped_walk_over_pickups_are_held_and_everything_else_is_let_through()
    {
        var p = Player(16, Filter(skip: [Twigs, Resin]));
        var other = Player(17, Filter(skip: [Twigs]));
        _hold.Set(p, on: true);
        Assert.True(_hold.Any);
        Assert.True(_hold.Covers(p.Entity));
        Assert.Empty(_asked);                                  // nothing held yet: nothing to ask again
        Assert.True(_hold.Holds(p.Entity, Twigs));
        Assert.True(_hold.Holds(p.Entity, Resin));
        Assert.False(_hold.Holds(p.Entity, Logs));             // not skipped: flies to them as before
        Assert.False(_hold.Holds(other.Entity, Twigs));        // another player without the choice: as before
        Assert.False(_hold.Holds(p.Entity, 0));                // an item not known is let through
        Assert.Equal(2, _hold.Held);
        Assert.Equal((p.Entity, Resin, ItemRefusal.Skipped), _hold.Last);
    }

    [Fact]
    public void The_only_list_holds_what_it_does_not_name()
    {
        var p = Player(16, Filter(FilterMode.Only, skip: [Logs], only: [Logs]));   // the skip list does not count in Only mode
        _hold.Set(p, on: true);
        Assert.False(_hold.Holds(p.Entity, Logs));
        Assert.True(_hold.Holds(p.Entity, Twigs));
        Assert.Equal(ItemRefusal.NotListed, _hold.Last.Why);
    }

    [Fact]
    public void The_gather_focus_holds_everything_but_its_item_even_one_on_the_skip_list()
    {
        var p = Player(16, Filter(skip: [Logs, Resin], focus: Logs));
        _hold.Set(p, on: true);
        Assert.False(_hold.Holds(p.Entity, Logs));   // F11 passes over the skip list, as in the loot loop
        Assert.True(_hold.Holds(p.Entity, Twigs));
        Assert.Equal(ItemRefusal.NotFocus, _hold.Last.Why);
        Assert.True(_hold.Holds(p.Entity, Resin));
    }

    [Fact]
    public void Each_player_is_held_by_their_own_filter()
    {
        var a = Player(16, Filter(skip: [Twigs]));
        var b = Player(17, Filter(skip: [Logs]));
        _hold.Set(a, on: true);
        _hold.Set(b, on: true);
        Assert.True(_hold.Holds(a.Entity, Twigs));
        Assert.False(_hold.Holds(a.Entity, Logs));
        Assert.True(_hold.Holds(b.Entity, Logs));
        Assert.False(_hold.Holds(b.Entity, Twigs));
    }

    [Fact]
    public void Turning_the_choice_off_asks_again_about_what_was_held()
    {
        var p = Player(16, Filter(skip: [Twigs]));
        _hold.Set(p, on: true);
        Assert.True(_hold.Holds(p.Entity, Twigs));
        _hold.Set(p, on: false);                     // the choice, auto loot, smashing or felling went off
        Assert.Equal([p.Entity], _asked);            // Kiln asks the game's next attempt again: the twigs fly to them
        Assert.False(_hold.Any);
        Assert.False(_hold.Holds(p.Entity, Twigs));
        _hold.Set(p, on: false);
        Assert.Single(_asked);                       // once
        Assert.Equal(1, _hold.Released);
    }

    [Fact]
    public void A_changed_filter_asks_again_once_and_holds_by_the_new_one()
    {
        var p = Player(16, Filter(skip: [Twigs]));
        _hold.Set(p, on: true);
        _hold.Set(p, on: true);
        Assert.Empty(_asked);                        // the same filter every step: nothing to ask
        p.Filter = Filter(skip: [Logs]);             // the skip list changed (LootLoop.RebuildFilter makes a new one)
        _hold.Set(p, on: true);
        Assert.Equal([p.Entity], _asked);            // the twigs held so far may come now
        _hold.Set(p, on: true);
        Assert.Single(_asked);
        Assert.False(_hold.Holds(p.Entity, Twigs));
        Assert.True(_hold.Holds(p.Entity, Logs));
        p.Filter = Filter(skip: [Logs], focus: Twigs);   // F11 on
        _hold.Set(p, on: true);
        Assert.Equal(2, _asked.Count);
        Assert.False(_hold.Holds(p.Entity, Twigs));
    }

    [Fact]
    public void The_filter_is_read_as_it_is_now_between_steps()
    {
        var p = Player(16, Filter(skip: [Twigs]));
        _hold.Set(p, on: true);
        p.Filter = Filter(skip: [Logs]);             // changed in this step, before SmashStep's Set
        Assert.False(_hold.Holds(p.Entity, Twigs));
        Assert.True(_hold.Holds(p.Entity, Logs));
    }

    [Fact]
    public void A_player_who_left_or_a_world_that_stops_is_forgotten_without_asking()
    {
        var p = Player(16, Filter(skip: [Twigs]));
        var q = Player(17, Filter(skip: [Twigs]));
        _hold.Set(p, on: true);
        _hold.Set(q, on: true);
        _hold.Holds(p.Entity, Twigs);
        _hold.Left(p.Entity);
        Assert.False(_hold.Covers(p.Entity));
        Assert.True(_hold.Any);
        _hold.Clear();
        Assert.False(_hold.Any);
        Assert.Equal(0, _hold.Held);
        Assert.Empty(_asked);
        var back = Player(16, Filter(skip: [Twigs]));   // the same id again, a new life: held from the start
        _hold.Set(back, on: true);
        Assert.True(_hold.Holds(back.Entity, Twigs));
        Assert.Empty(_asked);
    }

    [Fact]
    public void A_failing_ask_again_never_faults_the_step()
    {
        var hold = new PickupHold(_ => throw new InvalidOperationException("events.pickup is off"));
        var p = Player(16, Filter(skip: [Twigs]));
        hold.Set(p, on: true);
        p.Filter = Filter(skip: [Logs]);
        hold.Set(p, on: true);
        hold.Set(p, on: false);
        Assert.False(hold.Any);
        Assert.Equal(2, hold.Released);
    }

    // ------------------------------------------------- 0.2.29: the game's own collection of a loose drop (LootEvent)

    [Fact]
    public void Only_the_game_s_own_collection_of_a_loose_drop_is_judged_never_an_E_press_or_a_mod_s_loot()
    {
        // the action sequence's take (auto-collect loose loot, the area-loot key): offer 0, bypassInteraction set
        Assert.True(PickupHold.GameCollects(injected: false, byPlayer: true, offerId: 0, bypassInteraction: true));
        // E (the interaction's game event): its offer id, bypassInteraction clear
        Assert.False(PickupHold.GameCollects(injected: false, byPlayer: true, offerId: 41, bypassInteraction: false));
        Assert.False(PickupHold.GameCollects(injected: false, byPlayer: true, offerId: 41, bypassInteraction: true));
        Assert.False(PickupHold.GameCollects(injected: false, byPlayer: true, offerId: 0, bypassInteraction: false));
        // a loot a mod sends (Auto Loot's own takes too) has the same flags, and is Injected
        Assert.False(PickupHold.GameCollects(injected: true, byPlayer: true, offerId: 0, bypassInteraction: true));
        // not a player's (a chest or a villager receiving)
        Assert.False(PickupHold.GameCollects(injected: false, byPlayer: false, offerId: 0, bypassInteraction: true));
    }

    [Fact]
    public void A_collected_drop_is_held_by_its_own_item_or_its_template_s_and_only_for_a_player_with_the_choice()
    {
        // the loop's fixture: Twigs = 1 (skipped), Apple = 6; LoopRig.Twig is a ground pickup whose template gives Twigs
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        rig.Game.UpdatedBuild();
        var placed = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 0);      // the world's: its template's Twigs
        var dropped = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 1);     // a fell's drop carrying Twigs
        var apple = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 6);       // carrying an apple: not skipped
        var hold = new PickupHold(_ => { });
        Assert.False(LootServer.HoldsCollected(rig.Loop, hold, rig.Player, dropped.Id));   // nobody has the choice
        hold.Set(rig.Loop.Players[rig.Player], on: true);
        Assert.True(LootServer.HoldsCollected(rig.Loop, hold, rig.Player, placed.Id));
        Assert.True(LootServer.HoldsCollected(rig.Loop, hold, rig.Player, dropped.Id));
        Assert.False(LootServer.HoldsCollected(rig.Loop, hold, rig.Player, apple.Id));
        Assert.False(LootServer.HoldsCollected(rig.Loop, hold, new EntityId(99), dropped.Id));   // another player
        Assert.False(LootServer.HoldsCollected(null, hold, rig.Player, dropped.Id));             // no world
        Assert.Equal(2, hold.Held);
        Assert.Equal((rig.Player, 1u, ItemRefusal.Skipped), hold.Last);
    }

    [Fact]
    public void A_player_without_the_choice_does_not_read_or_classify_the_drop()
    {
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        var drop = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 1);
        var hold = new PickupHold(_ => { });
        hold.Set(rig.Loop.Players[rig.Player], true);

        Assert.False(LootServer.HoldsCollected(rig.Loop, hold, new EntityId(99), drop.Id));
        Assert.Equal(0, rig.Game.InspectCalls);
    }

    [Fact]
    public void Containers_corpses_and_harvest_plants_are_not_collected_drops()
    {
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        var hold = new PickupHold(_ => { });
        hold.Set(rig.Loop.Players[rig.Player], true);
        foreach (var template in new[] { LoopRig.Chest, LoopRig.Corpse, LoopRig.Bush, LoopRig.FogNest, LoopRig.Goat })
        {
            var target = rig.Game.Add(template, 1, LoopRig.OfferInv);
            Assert.False(LootServer.HoldsCollected(rig.Loop, hold, rig.Player, target.Id));
        }
        Assert.False(LootServer.HoldsCollected(rig.Loop, hold, rig.Player, new EntityId(9999)));
        Assert.Equal(0, hold.Held);
    }

    [Fact]
    public void Judging_a_walk_over_pickup_allocates_nothing()
    {
        var a = Player(16, Filter(skip: [Twigs, Resin]));
        var b = Player(17, Filter(FilterMode.Only, only: [Logs]));
        var c = Player(18, Filter(skip: [Logs], focus: Resin));
        var none = new EntityId(99);
        _hold.Set(a, on: true);
        _hold.Set(b, on: true);
        _hold.Set(c, on: true);
        uint[] items = [Logs, Twigs, Resin, 0, 12345];
        EntityId[] receivers = [a.Entity, b.Entity, c.Entity, none];
        var empty = new PickupHold(_ => { });

        void Round()
        {
            foreach (var r in receivers)
                foreach (var item in items)
                {
                    if (_hold.Any) _hold.Holds(r, item);
                    if (empty.Any) empty.Holds(r, item);   // the choice in effect for nobody: the flag only
                    _hold.Covers(r);
                }
            _hold.Set(a, on: true);   // SmashStep's every-step call with nothing changed
        }

        for (var i = 0; i < 200; i++) Round();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 5000; i++) Round();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(_hold.Held > 0);
    }

    [Fact]
    public void The_log_lines_say_what_stays_and_that_E_still_takes_it()
    {
        var line = PickupHold.Line(new EntityId(16), "Twigs", ItemRefusal.Skipped, 7);
        Assert.Contains("player 16", line);
        Assert.Contains("Twigs stays on the ground", line);
        Assert.Contains("on the skip list", line);
        Assert.Contains("E still takes it", line);
        Assert.Contains("7 walk-over pickup(s)", line);
        Assert.Contains("not on the only list", PickupHold.Line(new EntityId(16), "Twigs", ItemRefusal.NotListed, 1));
        Assert.Contains("gather focus", PickupHold.Line(new EntityId(16), "Twigs", ItemRefusal.NotFocus, 1));
        Assert.Contains("can be kept on the ground", PickupHold.WorksLine(true, null));
        var off = PickupHold.WorksLine(false, "symbol-missing");
        Assert.Contains("cannot be kept on the ground here (symbol-missing)", off);
        Assert.Contains("stays standing", off);
    }
}

public sealed class PickupHandlerReviewTests
{
    private const uint Twigs = 1798662696;
    private const System.Reflection.BindingFlags PrivateInstance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    private static void Set(LootServer server, string name, object value) =>
        typeof(LootServer).GetField(name, PrivateInstance)!.SetValue(server, value);

    private static T Get<T>(LootServer server, string name) =>
        (T)typeof(LootServer).GetField(name, PrivateInstance)!.GetValue(server)!;

    private static T Handler<T>(LootServer server, string name) where T : Delegate =>
        typeof(LootServer).GetMethod(name, PrivateInstance)!.CreateDelegate<T>(server);

    private static PlayerLoot Player(uint id) => new(new EntityId(id), new FakeClock())
    {
        Filter = ItemFilter.SkipOnly(new IgnoreList("", ItemTable.Empty()).WithIds([Twigs])),
    };

    private static ItemPickingUpEvent Pickup(EntityId receiver) => new(new DecisionId(1, 1),
        new EventEntityKey(receiver.Value, false, 0, 1, 1, 1),
        new EventEntityKey(100, false, 0, 2, 0, 0), new ItemId(Twigs), 1, null, 1);

    [Fact]
    public void The_real_refused_pickup_handler_allocates_nothing_without_a_log_line()
    {
        var server = new LootServer(new Data());
        var player = Player(16);
        Get<PickupHold>(server, "_hold").Set(player, true);
        Set(server, "_nextHeldLine", long.MaxValue);
        var handle = Handler<Action<ItemPickingUpEvent>>(server, "OnPickingUp");
        for (var i = 0; i < 1000; i++) handle(Pickup(player.Entity));
        var events = Enumerable.Range(0, 1000).Select(_ => Pickup(player.Entity)).ToArray();

        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var e in events) handle(e);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.All(events, e => Assert.True(e.Canceled));
        Assert.Equal(0, allocated);
    }

    private static LootEvent Collected(EntityId player, EntityId drop, uint offer = 0, bool bypass = true,
        bool injected = false)
    {
        var e = new LootEvent();
        foreach (var (name, value) in new (string, object)[]
                 { ("Guest", player), ("Host", drop), ("OfferId", offer), ("BypassInteraction", bypass),
                   ("LootAll", true), ("Injected", injected) })
            typeof(LootEvent).GetProperty(name)!.SetValue(e, value);
        return e;
    }

    [Fact]
    public void The_real_collected_drop_handler_does_not_allocate_a_closure_per_refusal()
    {
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        var drop = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 1);
        var server = new LootServer(rig.Data);
        Set(server, "_loop", rig.Loop);
        Get<PickupHold>(server, "_hold").Set(rig.Loop.Players[rig.Player], true);
        Set(server, "_nextHeldLine", long.MaxValue);
        var handle = Handler<Action<LootEvent>>(server, "OnLoot");
        for (var i = 0; i < 1000; i++) handle(Collected(rig.Player, drop.Id));
        var events = Enumerable.Range(0, 1000).Select(_ => Collected(rig.Player, drop.Id)).ToArray();
        var inspections = rig.Game.InspectCalls;

        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var e in events) handle(e);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.All(events, e => Assert.True(e.Canceled));
        Assert.Equal(inspections, rig.Game.InspectCalls);   // the template is cached, not inspected each step
        Assert.Equal(0, allocated);   // the real Kiln pickup read still allocates its small byte buffer
    }

    [Fact]
    public void The_real_collected_drop_handler_passes_E_injected_loot_and_other_players_and_rate_limits_its_log()
    {
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        var drop = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 1);
        var server = new LootServer(rig.Data);
        Set(server, "_loop", rig.Loop);
        var hold = Get<PickupHold>(server, "_hold");
        hold.Set(rig.Loop.Players[rig.Player], true);
        var handle = Handler<Action<LootEvent>>(server, "OnLoot");
        foreach (var e in new[] { Collected(rig.Player, drop.Id, offer: 41, bypass: false),
                     Collected(rig.Player, drop.Id, injected: true), Collected(new EntityId(99), drop.Id),
                     Collected(new EntityId(2000), drop.Id) })
        {
            handle(e);
            Assert.False(e.Canceled);
        }
        var clock = Get<TickClock>(server, "_clock");
        handle(Collected(rig.Player, drop.Id));
        var firstLine = Get<long>(server, "_heldAtLine");
        for (var i = 0; i < 1000; i++) handle(Collected(rig.Player, drop.Id));
        Assert.Equal(firstLine, Get<long>(server, "_heldAtLine"));
        Assert.Equal(60_000, Get<long>(server, "_nextHeldLine") - clock.NowMs);
        for (var i = 0; i < 6; i++) clock.Advance(10_000);   // TickClock caps a single advance at 10 s
        handle(Collected(rig.Player, drop.Id));
        Assert.Equal(hold.Held, Get<long>(server, "_heldAtLine"));
        hold.Set(rig.Loop.Players[rig.Player], false);
        var released = Collected(rig.Player, drop.Id);
        handle(released);
        Assert.False(released.Canceled);
    }

    [Fact]
    public void Unloading_the_mod_asks_again_even_if_another_pickup_listener_keeps_the_world_running()
    {
        var server = new LootServer(new Data());
        var asked = new List<EntityId>();
        var hold = new PickupHold(asked.Add);
        var a = Player(16);
        var b = Player(17);
        hold.Set(a, true);
        hold.Set(b, true);
        Assert.True(hold.Holds(a.Entity, Twigs));
        Assert.True(hold.Holds(b.Entity, Twigs));
        Set(server, "_hold", hold);
        Set(server, "_started", true);
        Set(server, "_running", true);

        server.Stop();

        Assert.False(hold.Any);
        Assert.Equal([a.Entity, b.Entity], asked);
    }

    [Fact]
    public void Turning_the_choice_off_releases_pickups_even_when_the_loot_step_throws()
    {
        var data = new Data();
        var clock = new FakeClock();
        var attempts = 0;
        var loop = new LootLoop(new LootServerTests.FakeGame(), clock, data, (_, _) => { }, _ => { }, () =>
        {
            attempts++;
            throw new InvalidOperationException("a game read failed");
        });
        var player = loop.Join(new EntityId(16));
        loop.SetPersonal(player.Entity, new PersonalSettings { FellTrees = true, TreesWithSkipped = SkippedTrees.CutDown });
        var asked = new List<EntityId>();
        var hold = new PickupHold(asked.Add);
        hold.Set(player, true);
        loop.SetPersonal(player.Entity, new PersonalSettings { FellTrees = true });
        var server = new LootServer(data);
        var config = (ModConfig<ServerSettings>)Activator.CreateInstance(typeof(ModConfig<ServerSettings>), PrivateInstance,
            binder: null, args: [null, "pickup-review", ConfigKind.Server], culture: null)!;
        Set(server, "_config", config);
        Set(server, "_loop", loop);
        Set(server, "_hold", hold);
        Set(server, "_running", true);
        Set(server, "_enabled", true);
        Set(server, "_looting", true);
        var tick = Handler<TickHandler>(server, "OnTick");

        tick(default);

        Assert.Equal(1, attempts);
        Assert.False(hold.Any);
        Assert.Equal([player.Entity], asked);
    }
}

public sealed class TreesWithSkippedSettingTests
{
    [Fact]
    public void Leave_standing_is_the_default_so_nothing_changes_for_anyone_who_does_not_pick_it()
    {
        Assert.Equal(SkippedTrees.LeaveStanding, new PersonalSettings().TreesWithSkipped);
        Assert.Equal(SkippedTrees.LeaveStanding, new ServerSettings().Defaults.TreesWithSkipped);
        Assert.Equal(SkippedTrees.LeaveStanding, default(SkippedTrees));
        foreach (var id in BuiltInProfiles.Ids)
            Assert.Equal(SkippedTrees.LeaveStanding, BuiltInProfiles.Settings(id).TreesWithSkipped);
    }

    [Fact]
    public void The_server_keeps_the_choice_and_reads_an_unknown_value_as_leave_standing()
    {
        var mine = new PersonalSettings { FellTrees = true, TreesWithSkipped = SkippedTrees.CutDown };
        Assert.Equal(SkippedTrees.CutDown, SettingsRules.Clamp(mine, new ServerLimits()).TreesWithSkipped);
        // felling not allowed: fellTrees goes off, which is what decides; the choice is kept for another server
        var capped = SettingsRules.Clamp(mine, new ServerLimits { AllowFelling = false });
        Assert.False(capped.FellTrees);
        Assert.Equal(SkippedTrees.CutDown, capped.TreesWithSkipped);
        Assert.Equal(["fellTrees"], SettingValues.Differing(mine, capped).Select(s => s.Key));
        mine.TreesWithSkipped = (SkippedTrees)7;
        Assert.Equal(SkippedTrees.LeaveStanding, SettingsRules.Clamp(mine, new ServerLimits()).TreesWithSkipped);
    }

    [Fact]
    public void The_choice_crosses_the_network_and_an_older_game_or_server_reads_as_leave_standing()
    {
        var s = new PersonalSettings { FellTrees = true, TreesWithSkipped = SkippedTrees.CutDown };
        var json = SettingsJson.Write(s);
        Assert.Contains("\"treesWithSkipped\"", json);
        Assert.Equal(SkippedTrees.CutDown, SettingsJson.Read(json)!.TreesWithSkipped);
        // a 0.2.24 game sends no such key
        var old = SettingsJson.Read("{\"fellTrees\":true,\"skipList\":\"=Material_T1_Twigs\"}")!;
        Assert.True(old.FellTrees);
        Assert.Equal(SkippedTrees.LeaveStanding, old.TreesWithSkipped);
    }

    [Fact]
    public void A_profile_keeps_the_choice_by_name_and_an_older_profile_reads_as_leave_standing()
    {
        var book = ProfileBook.Seed(new PersonalSettings(), "Mine");
        var id = book.Add("Lumber", null, new PersonalSettings { FellTrees = true, TreesWithSkipped = SkippedTrees.CutDown })!;
        var json = book.ToJson();
        Assert.Contains("\"treesWithSkipped\": \"cutDown\"", json);
        var back = ProfileBook.FromJson(json)!;
        Assert.Equal(SkippedTrees.CutDown, back.SettingsOf(id)!.TreesWithSkipped);
        var older = ProfileBook.FromJson("{\"format\":\"kiln-auto-loot-profiles\",\"version\":1,\"active\":\"a\",\"profiles\":[" +
                                         "{\"id\":\"a\",\"settings\":{\"fellTrees\":true}}]}")!;
        Assert.Equal(SkippedTrees.LeaveStanding, older.SettingsOf("a")!.TreesWithSkipped);
    }

    [Fact]
    public void The_window_shows_it_as_picker_buttons_right_under_cut_down_trees()
    {
        var smashing = SettingCatalog.Pages.Single(p => p.Key == "smashing").Settings.ToList();
        Assert.Equal(["smash", "smashBuildables", "fellTrees", "treesWithSkipped", "smashHives", "blastMining"], smashing.Select(s => s.Key));
        var spec = smashing.Single(s => s.Key == "treesWithSkipped");
        Assert.Equal(WidgetKind.Pick, spec.Kind);
        Assert.Equal(SettingOwner.Personal, spec.Owner);
        Assert.Equal(["LeaveStanding", "CutDown"], SettingValues.ChoiceNames(typeof(PersonalSettings), "treesWithSkipped"));
        Assert.Contains("treesWithSkipped", SettingCatalog.CorpsesOnlyDecides);   // Loot corpses only cuts no trees
        var s = new PersonalSettings();
        Assert.Equal(0, SettingValues.ChoiceIndex(s, "treesWithSkipped"));
        SettingValues.Set(s, "treesWithSkipped", "CutDown");                     // what a click on the second button saves
        Assert.Equal(SkippedTrees.CutDown, s.TreesWithSkipped);
        Assert.Equal(1, SettingValues.ChoiceIndex(s, "treesWithSkipped"));
        Assert.Equal("Cut down, leave skipped items on the ground", SettingValues.Describe(spec, s, german: false));
        Assert.Equal("Stehen lassen", SettingValues.Describe(spec, new PersonalSettings(), german: true));
    }

    [Fact]
    public void Its_texts_say_what_it_does_in_player_words()
    {
        Assert.Equal("Trees with skipped items", Texts.Label("treesWithSkipped", false));
        Assert.Equal("smashing", Texts.SectionOf("treesWithSkipped"));
        foreach (var german in new[] { false, true })
            foreach (var value in Enum.GetNames<SkippedTrees>())
                Assert.NotEqual("treesWithSkipped." + value, Texts.Get("treesWithSkipped." + value, german));
        Assert.Equal("Leave standing", Texts.Get("treesWithSkipped.LeaveStanding", false));
        var help = Texts.Help("treesWithSkipped", false);
        Assert.Contains("E still takes it", help);                               // taking one by hand stays allowed
        Assert.Contains("nothing you skip flies to you", help);                  // every walk-over pickup, said plainly
        Assert.Contains("from a tree or from anything else", help);
        Assert.Contains("Needs Cut down trees", help);
        Assert.Contains("auto-collect loose loot", help);
        Assert.Contains("area-loot key", help);
        var de = Texts.Help("treesWithSkipped", true);
        Assert.Contains("mit E nimmst du es trotzdem", de);
        Assert.Contains("automatisch", de);
        Assert.Contains("Taste zum Einsammeln", de);
        Assert.Contains("Trees with skipped items", Texts.Help("fellTrees", false));
        foreach (var text in new[] { help, de, Texts.Help("fellTrees", false), Texts.Help("fellTrees", true) })
        {
            Assert.DoesNotContain("port", text.Split(' ', ',', '.', ';', ':', '(', ')'));
            Assert.DoesNotContain("Kiln", text);
        }
    }
}
