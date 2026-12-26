// SPDX-License-Identifier: MIT
// Proves and guards the double-yield race on plants (and other DefaultInventory-without-Inventory targets) when
// Auto Loot's injected LootInteractionEvent meets a player's E press (or another player's Auto Loot / E press) in the
// same step or before destroy_loot_container removes the entity.
using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class PlantOnceTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>Models the game engine's interaction_attempt (0xa6840), immediate_loot_action (0x1a84b0) and
    /// loot_pickup_item (0x1ac590 / 0x1a0390) around the real LootLoop and LootServer subscribed on Kiln's event bus.</summary>
    private sealed class RaceRig : IDisposable
    {
        public readonly KilnHarness Kiln = new();
        public readonly LoopRig LoopRig;
        public readonly LootServer Server;
        public readonly Dictionary<EntityId, PlantState> Engine = new();
        public readonly Dictionary<EntityId, bool> BagsFull = new();
        public readonly List<(EntityId Guest, EntityId Host, string Kind)> Yields = [];
        public ulong Step = 50;

        public sealed class PlantState
        {
            public bool HasDefaultInventory;
            public bool HasInventory;
            public bool DestroyOnLootActive = true;
            public bool ShouldDestroy;
            public bool DestroyOnLootActivated;
            public uint AcceptedOfferId;
            public EntityId AcceptedBy;
            public int YieldAmount = 1;
        }

        public RaceRig(Action<PersonalSettings>? settings = null, bool startServer = true)
        {
            LoopRig = new LoopRig(s =>
            {
                s.OpenDelay = 0;
                settings?.Invoke(s);
            });
            Server = new LootServer(LoopRig.Data);
            if (startServer)
            {
                Kiln.Run(() => Server.Start());
                SetField(Server, "_running", true);
                SetField(Server, "_enabled", true);
                SetField(Server, "_looting", true);
                SetField(Server, "_loop", LoopRig.Loop);
            }
        }

        public FakeEntity AddPlant(Guid template, double x = 2, uint offerId = 5, bool hasDefaultInventory = true,
            bool hasInventory = false, uint? pickupItem = null, bool destroyOnLootReadable = true)
        {
            var comps = hasInventory
                ? new[] { LootLoop.OfferComponent, LootLoop.InventoryComponent }
                : new[] { LootLoop.OfferComponent };
            var e = LoopRig.Game.Add(template, x, comps, pickupItem);
            e.Offer = new Offer(true, false, offerId);
            e.HasDefaultInventory = hasDefaultInventory;
            e.HasAcceptData = true;
            e.Taken = destroyOnLootReadable ? TakenState.NotTaken : TakenState.Unknown;
            Engine[e.Id] = new PlantState
            {
                HasDefaultInventory = hasDefaultInventory,
                HasInventory = hasInventory,
                DestroyOnLootActive = destroyOnLootReadable,
            };
            return e;
        }

        public EntityId AddSecondPlayer(Action<PersonalSettings>? settings = null, double x = 0)
        {
            var q = LoopRig.Game.AddPlayer(x: x);
            var s = new PersonalSettings { OpenDelay = 0 };
            settings?.Invoke(s);
            LoopRig.Loop.SetPersonal(q, s);
            return q;
        }

        /// <summary>Models interaction_attempt (0xa6840): accepts an offer, stores lastAcceptData and increments offerId.
        /// Note: interaction_attempt does NOT check DestroyOnLoot.shouldDestroy.</summary>
        public bool GameAccept(EntityId guest, FakeEntity host, uint offerId)
        {
            if (!host.Offer.Usable || host.Offer.OfferId != offerId) return false;
            var st = Engine[host.Id];
            st.AcceptedBy = guest;
            st.AcceptedOfferId = offerId;
            host.AcceptedBy = guest;
            host.AcceptedOfferId = offerId;
            host.HasAcceptData = true;
            host.Offer = new Offer(true, false, offerId + 1);
            return true;
        }

        /// <summary>Applies every queued Interact from Auto Loot through interaction_attempt.</summary>
        public void DrainInteracts()
        {
            foreach (var (guest, hostId, offerId) in LoopRig.Game.Interacts)
                if (LoopRig.Game.Entities.TryGetValue(hostId, out var host))
                    GameAccept(guest, host, offerId);
            LoopRig.Game.Interacts.Clear();
        }

        /// <summary>Builds a LootEvent matching Kiln's intercept_pre for either Auto Loot's Gameplay.Inject.Loot
        /// (offer 0, lootAll true, bypassInteraction true, injected true) or the player's E press
        /// (actor_game_events 0x7b1f0: offer = accepted offerId, bypassInteraction false, injected false).</summary>
        public LootEvent MakeLoot(EntityId guest, EntityId host, uint offerId, bool bypass, bool injected, ulong? step = null)
        {
            var e = new LootEvent();
            foreach (var (name, value) in new (string, object)[]
                     {
                         ("Step", step ?? Step),
                         ("Guest", guest),
                         ("Host", host),
                         ("OfferId", offerId),
                         ("LootAll", true),
                         ("BypassInteraction", bypass),
                         ("Injected", injected),
                     })
                typeof(LootEvent).GetProperty(name)!.SetValue(e, value);
            return e;
        }

        /// <summary>Drains all queued Auto Loot Loots as injected LootEvents.</summary>
        public List<LootEvent> TakeInjectedLoots(ulong? step = null)
        {
            var list = LoopRig.Game.Loots
                .Select(l => MakeLoot(l.Guest, l.Host, offerId: 0, bypass: true, injected: true, step: step))
                .ToList();
            LoopRig.Game.Loots.Clear();
            return list;
        }

        /// <summary>Runs one server step: Pre dispatches all pending LootEvents through Kiln's bus (LootServer's real
        /// handlers), then SimStep executes every surviving event in immediate_loot_action (0x1a84b0) /
        /// loot_pickup_item (0x1ac590).</summary>
        public void RunStep(params LootEvent[] pendingLoots)
        {
            var surviving = new List<LootEvent>();
            Kiln.Run(() =>
            {
                foreach (var ev in pendingLoots)
                {
                    Events.Post(ev);
                    if (!ev.Canceled) surviving.Add(ev);
                }
            });
            // SimStep: immediate_loot_action (0x1a84b0) processes every surviving LootInteractionEvent in order.
            foreach (var ev in surviving)
                RunImmediateLootAction(ev);
            LoopRig.Loop.AdvanceGuardTick();
            Step++;
        }

        private void RunImmediateLootAction(LootEvent ev)
        {
            if (!LoopRig.Game.Entities.TryGetValue(ev.Host, out var host)) return;
            if (!host.Offer.Present) return;
            var st = Engine[ev.Host];
            // 0x1a865a..0x1a8670: when bypassInteraction == 0, lastAcceptData must match guest and offerId.
            if (!ev.BypassInteraction && (st.AcceptedBy != ev.Guest || st.AcceptedOfferId != ev.OfferId))
                return;

            // Path A (0x1a8b1b): host has Inventory -> moves stacks out of real slots (never creates anew).
            if (st.HasInventory)
            {
                if (host.Slots is not { Count: > 0 } || BagsFull.GetValueOrDefault(ev.Guest)) return;
                foreach (var s in host.Slots)
                    Yields.Add((ev.Guest, ev.Host, $"inv:{s.Item}x{s.Count}"));
                host.Slots.Clear();
                return;
            }

            // Path B (0x1a87e8..0x1a8aa3): no Inventory, has DefaultInventory -> InventoryAddItems anew, all-or-nothing.
            // Does NOT check DestroyOnLoot.shouldDestroy (0x1a8a36..0x1a8a99 still commits!).
            if (st.HasDefaultInventory)
            {
                if (BagsFull.GetValueOrDefault(ev.Guest)) return;   // InventoryRollback: shouldDestroy stays false
                if (st.DestroyOnLootActive)
                {
                    st.ShouldDestroy = true;
                    st.DestroyOnLootActivated = true;
                    host.Taken = TakenState.Taken;
                }
                Yields.Add((ev.Guest, ev.Host, "default_inventory"));
                return;
            }

            // Pure loose pickup (loot_pickup_item 0x1ac590 / 0x1a0390): checks shouldDestroy (0x1ac643 / 0x1a03bb).
            if (host.PickupItem is not null)
            {
                if (st.ShouldDestroy && st.DestroyOnLootActive) return;   // error 0x12: already destroying
                if (BagsFull.GetValueOrDefault(ev.Guest)) return;
                if (st.DestroyOnLootActive)
                {
                    st.ShouldDestroy = true;
                    st.DestroyOnLootActivated = true;
                    host.Taken = TakenState.Taken;
                }
                Yields.Add((ev.Guest, ev.Host, "pickup"));
            }
        }

        public void Dispose()
        {
            Kiln.Run(() => Server.Stop());
            Kiln.Dispose();
        }
    }

    private static void SetField(object target, string name, object value) =>
        target.GetType().GetField(name, PrivateInstance)!.SetValue(target, value);

    [Fact]
    public void Same_step_Auto_Loot_first_then_player_E_gives_a_plants_yield_only_once()
    {
        using var rig = new RaceRig();
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5);

        // Scan 1: Auto Loot sends Accept(5). Game accepts -> offerId becomes 6, lastAcceptData = (P, 5).
        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        // Player also presses E on offer 6 (accepted -> offerId 7, lastAcceptData = (P, 6)).
        Assert.True(rig.GameAccept(rig.LoopRig.Player, plant, 6));

        // Scan 2: Auto Loot sees offer changed -> queues Inject.Loot(P, plant, bypass=true).
        rig.LoopRig.ScanAfter(100);
        var autoLoot = Assert.Single(rig.TakeInjectedLoots());
        var playerE = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 6, bypass: false, injected: false);

        // Both arrive in the same server step's Pre: Auto Loot first, player's E second.
        rig.RunStep(autoLoot, playerE);

        Assert.Single(rig.Yields);
    }

    [Fact]
    public void Same_step_player_E_first_then_Auto_Loot_gives_a_plants_yield_only_once()
    {
        using var rig = new RaceRig();
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5);

        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        Assert.True(rig.GameAccept(rig.LoopRig.Player, plant, 6));

        rig.LoopRig.ScanAfter(100);
        var autoLoot = Assert.Single(rig.TakeInjectedLoots());
        var playerE = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 6, bypass: false, injected: false);

        // Same step, opposite buffer order: player's E first, Auto Loot second.
        rig.RunStep(playerE, autoLoot);

        Assert.Single(rig.Yields);
    }

    [Fact]
    public void Auto_Loot_in_step_N_then_player_E_in_step_N_plus_1_before_despawn_gives_yield_only_once()
    {
        using var rig = new RaceRig();
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5);

        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        Assert.True(rig.GameAccept(rig.LoopRig.Player, plant, 6));

        rig.LoopRig.ScanAfter(100);
        var autoLoot = Assert.Single(rig.TakeInjectedLoots());

        // Step N: Auto Loot commits -> shouldDestroy = true, plant still stands waiting for destroy_loot_container.
        rig.RunStep(autoLoot);
        Assert.Single(rig.Yields);
        Assert.True(rig.Engine[plant.Id].ShouldDestroy);

        // Step N+1: player's E arrives while the plant has not despawned yet.
        var playerE = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 6, bypass: false, injected: false);
        rig.RunStep(playerE);

        Assert.Single(rig.Yields);
    }

    [Fact]
    public void Player_E_in_step_N_then_Auto_Loot_in_step_N_plus_1_before_despawn_gives_yield_only_once()
    {
        using var rig = new RaceRig();
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5);

        // Player presses E first -> accepted offer 5 -> offerId becomes 6.
        Assert.True(rig.GameAccept(rig.LoopRig.Player, plant, 5));
        var playerE = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 5, bypass: false, injected: false);
        // Step N: player's E commits -> shouldDestroy = true; plant still stands waiting for despawn.
        rig.RunStep(playerE);
        Assert.Single(rig.Yields);

        // Meanwhile Auto Loot scans the still-standing plant and tries to loot it.
        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        rig.LoopRig.ScanAfter(100);
        var autoLoots = rig.TakeInjectedLoots();
        if (autoLoots.Count > 0) rig.RunStep(autoLoots.ToArray());

        Assert.Single(rig.Yields);
    }

    [Fact]
    public void Two_players_with_Auto_Loot_at_the_same_plant_get_only_one_yield_total()
    {
        using var rig = new RaceRig();
        var q = rig.AddSecondPlayer();
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5);

        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        rig.LoopRig.ScanAfter(100);
        var loots = rig.TakeInjectedLoots();
        Assert.NotEmpty(loots);

        rig.RunStep(loots.ToArray());
        // Follow-up scan in case the second player only sent Accept on the first scan.
        rig.DrainInteracts();
        rig.LoopRig.ScanAfter(100);
        var more = rig.TakeInjectedLoots();
        if (more.Count > 0) rig.RunStep(more.ToArray());

        Assert.Single(rig.Yields);
    }

    [Fact]
    public void Ripe_crop_fognest_crystal_creature_drop_pile_and_bait_swarm_also_give_yield_only_once()
    {
        foreach (var (tpl, pickup, configure) in new (Guid, uint?, Action<PersonalSettings>)[]
                 {
                     (LoopRig.Crop, null, s => s.Crops = true),
                     (LoopRig.FogNest, null, s => s.GroundLoot = true),
                     (LoopRig.Bones, null, s => s.Corpses = true),
                     (LoopRig.Frogs, null, s => s.Critters = true),
                 })
        {
            using var rig = new RaceRig(configure);
            var target = rig.AddPlant(tpl, offerId: 5, hasDefaultInventory: true, hasInventory: false, pickupItem: pickup);

            rig.LoopRig.ScanAfter(100);
            rig.DrainInteracts();
            var acceptedOffer = target.Offer.OfferId;
            Assert.True(rig.GameAccept(rig.LoopRig.Player, target, acceptedOffer));

            var autoLoots = rig.TakeInjectedLoots();
            if (autoLoots.Count == 0)
            {
                rig.LoopRig.ScanAfter(100);
                autoLoots = rig.TakeInjectedLoots();
            }
            var autoLoot = Assert.Single(autoLoots);
            var playerE = rig.MakeLoot(rig.LoopRig.Player, target.Id, offerId: acceptedOffer, bypass: false, injected: false);

            rig.RunStep(autoLoot, playerE);
            Assert.Single(rig.Yields);
        }
    }

    [Fact]
    public void Chest_corpse_and_pure_loose_pickup_do_not_duplicate_even_when_both_requests_run()
    {
        // Chest (has Inventory -> Path A moves real slots out)
        using (var rig = new RaceRig(s => s.Chests = true))
        {
            var chest = rig.AddPlant(LoopRig.Chest, offerId: 5, hasDefaultInventory: true, hasInventory: true);
            chest.Slots = [new ContainerSlot(1, 2, 5)];
            rig.LoopRig.ScanAfter(100);
            rig.DrainInteracts();
            Assert.True(rig.GameAccept(rig.LoopRig.Player, chest, 6));
            rig.LoopRig.ScanAfter(100);
            var autoLoot = Assert.Single(rig.TakeInjectedLoots());
            var playerE = rig.MakeLoot(rig.LoopRig.Player, chest.Id, offerId: 6, bypass: false, injected: false);
            rig.RunStep(autoLoot, playerE);
            Assert.Single(rig.Yields);
        }

        // Pure loose pickup (no DefaultInventory -> loot_pickup_item checks shouldDestroy)
        using (var rig = new RaceRig(s => s.GroundLoot = true))
        {
            var drop = rig.AddPlant(LoopRig.Twig, offerId: 5, hasDefaultInventory: false, hasInventory: false, pickupItem: 1);
            Assert.True(rig.GameAccept(rig.LoopRig.Player, drop, 5));
            rig.LoopRig.ScanAfter(100);
            var autoLoot = Assert.Single(rig.TakeInjectedLoots());
            var playerE = rig.MakeLoot(rig.LoopRig.Player, drop.Id, offerId: 5, bypass: false, injected: false);
            rig.RunStep(autoLoot, playerE);
            Assert.Single(rig.Yields);
        }
    }

    [Fact]
    public void Stale_player_offer_before_Auto_Loot_in_same_step_does_not_steal_the_plants_yield()
    {
        using var rig = new RaceRig();
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5);

        // Player accepted 5 -> offerId 6, then Auto Loot accepts 6 -> offerId 7 (lastAcceptData is now (P, 6)).
        Assert.True(rig.GameAccept(rig.LoopRig.Player, plant, 5));
        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        rig.LoopRig.ScanAfter(100);
        var autoLoot = Assert.Single(rig.TakeInjectedLoots());

        // Player's stale event (offerId 5 != lastAcceptData.offerId 6) arrives BEFORE Auto Loot in the same step.
        var stalePlayerE = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 5, bypass: false, injected: false);
        rig.RunStep(stalePlayerE, autoLoot);

        // Stale event is ignored by the game; Auto Loot still runs and yields once (never 0 yields).
        Assert.Single(rig.Yields);
    }

    [Fact]
    public void Full_bags_on_first_attempt_rolls_back_and_still_yields_once_when_room_opens()
    {
        using var rig = new RaceRig();
        var p2 = rig.AddSecondPlayer();
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5);

        // Player 1's Auto Loot arms and sends loot-all; Player 2 presses E in the same step with FULL bags.
        rig.BagsFull[p2] = true;
        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        Assert.True(rig.GameAccept(p2, plant, plant.Offer.OfferId));
        var p2Offer = plant.AcceptedOfferId;

        rig.LoopRig.ScanAfter(100);
        var autoLoot = Assert.Single(rig.TakeInjectedLoots());
        var p2FullE = rig.MakeLoot(p2, plant.Id, offerId: p2Offer, bypass: false, injected: false);

        // Step N: Player 2's E arrives first (full bags -> rolls back, shouldDestroy stays false),
        // Auto Loot arrives second (canceled in step N, Unloot undoes Visits.Loots).
        rig.RunStep(p2FullE, autoLoot);
        Assert.Empty(rig.Yields);
        Assert.Equal(TakenState.NotTaken, plant.Taken);

        // Next tick + scan (100 ms later): Auto Loot retries and gives Player 1 the plant's yield!
        rig.LoopRig.Loop.AdvanceGuardTick();
        rig.LoopRig.Clock.NowMs += 200;
        rig.LoopRig.ScanAfter(100);
        var retry = Assert.Single(rig.TakeInjectedLoots());
        rig.RunStep(retry);

        Assert.Single(rig.Yields);
        Assert.Equal(rig.LoopRig.Player, rig.Yields[0].Guest);
    }

    [Fact]
    public void Higher_priority_mod_canceling_first_event_does_not_block_second_event_in_same_step()
    {
        using var rig = new RaceRig();
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5);

        // Another mod at Normal priority cancels Player's E (e.g., zone protection).
        using var blocker = rig.Kiln.Run(() => Events.On<LootEvent>(e =>
        {
            if (!e.Injected) e.Cancel();
        }, EventPriority.Normal));

        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        Assert.True(rig.GameAccept(rig.LoopRig.Player, plant, 6));
        rig.LoopRig.ScanAfter(100);
        var autoLoot = Assert.Single(rig.TakeInjectedLoots());
        var blockedPlayerE = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 6, bypass: false, injected: false);

        // Canceled event arrives first, Auto Loot second -> Auto Loot MUST still give the yield (1, not 0).
        rig.RunStep(blockedPlayerE, autoLoot);

        Assert.Single(rig.Yields);
    }

    [Fact]
    public void Reused_entity_id_with_new_SpawnStamp_is_not_blocked_by_previous_plant()
    {
        using var rig = new RaceRig();
        var first = rig.AddPlant(LoopRig.Bush, offerId: 5);
        first.Serial = 0;   // game-spawned entities carry serial 0; SpawnStamp distinguishes them
        var reusedId = first.Id;

        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        rig.LoopRig.ScanAfter(100);
        var firstLoot = Assert.Single(rig.TakeInjectedLoots());
        rig.RunStep(firstLoot);
        Assert.Single(rig.Yields);

        // First plant despawns, game reuses its EntityId for a brand-new plant with a new SpawnStamp.
        var second = rig.LoopRig.Game.Reuse(reusedId, LoopRig.Bush, 2, [LootLoop.OfferComponent]);
        second.Serial = 0;
        second.Offer = new Offer(true, false, 1);
        second.HasDefaultInventory = true;
        second.HasAcceptData = true;
        second.Taken = TakenState.NotTaken;
        rig.Engine[second.Id] = new RaceRig.PlantState { HasDefaultInventory = true, HasInventory = false };

        rig.LoopRig.Clock.NowMs += 200;
        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        rig.LoopRig.ScanAfter(100);
        var secondLoot = Assert.Single(rig.TakeInjectedLoots());
        rig.RunStep(secondLoot);

        Assert.Equal(2, rig.Yields.Count);
    }

    [Fact]
    public void Plant_Auto_Loot_never_touched_is_never_canceled_for_manual_harvest()
    {
        using var rig = new RaceRig(s => s.Plants = false);
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5);

        rig.LoopRig.ScanAfter(100);
        Assert.Empty(rig.LoopRig.Game.Interacts);
        Assert.Empty(rig.LoopRig.Game.Loots);

        Assert.True(rig.GameAccept(rig.LoopRig.Player, plant, 5));
        var playerE = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 5, bypass: false, injected: false);
        rig.RunStep(playerE);

        Assert.False(playerE.Canceled);
        Assert.Single(rig.Yields);
        Assert.Equal(0, rig.LoopRig.Loop.GuardRefused);
    }

    [Fact]
    public void Unreadable_DestroyOnLoot_fallback_still_blocks_double_yield_and_allows_retry_after_SentMs()
    {
        using var rig = new RaceRig();
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5, destroyOnLootReadable: false);

        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        Assert.True(rig.GameAccept(rig.LoopRig.Player, plant, 6));
        rig.LoopRig.ScanAfter(100);
        var autoLoot = Assert.Single(rig.TakeInjectedLoots());
        rig.RunStep(autoLoot);
        Assert.Single(rig.Yields);

        // Step N+1 within SentMs (2000 ms): DestroyOnLoot cannot be read (TakenState.Unknown), fallback still blocks!
        rig.LoopRig.Clock.NowMs += 500;
        var playerE = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 6, bypass: false, injected: false);
        rig.RunStep(playerE);
        Assert.True(playerE.Canceled);
        Assert.Single(rig.Yields);

        // After SentMs (2000 ms): if the entity still stands (e.g. first try rolled back), a later press is allowed.
        rig.LoopRig.Clock.NowMs += PlantLootGuard.SentMs + 100;
        var laterE = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 6, bypass: false, injected: false);
        rig.RunStep(laterE);
        Assert.False(laterE.Canceled);
    }

    [Fact]
    public void Dual_component_pickup_with_DefaultInventory_gives_yield_only_once()
    {
        // 75 templates in Enshrouded have both PickupItem/DynamicRuntimePickupItem AND non-zero DefaultInventory
        // without Inventory (e.g. glow shrooms, night berries): PickupTarget must arm PlantLootGuard too.
        using var rig = new RaceRig(s => s.GroundLoot = true);
        var shroom = rig.AddPlant(LoopRig.Twig, offerId: 5, hasDefaultInventory: true, hasInventory: false, pickupItem: 1);
        Assert.True(rig.GameAccept(rig.LoopRig.Player, shroom, 5));

        rig.LoopRig.ScanAfter(100);
        var autoLoot = Assert.Single(rig.TakeInjectedLoots());
        var playerE = rig.MakeLoot(rig.LoopRig.Player, shroom.Id, offerId: 5, bypass: false, injected: false);

        rig.RunStep(autoLoot, playerE);
        Assert.Single(rig.Yields);
    }

    [Fact]
    public void Player_E_in_Pre_before_same_tick_scan_causes_Auto_Loot_to_wait()
    {
        using var rig = new RaceRig();
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5);

        // Scan 1: Auto Loot sends Accept(5) -> offer 6.
        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        // Player presses E on offer 6 -> offer 7.
        Assert.True(rig.GameAccept(rig.LoopRig.Player, plant, 6));
        var playerE = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 6, bypass: false, injected: false);

        // Pre fires Player's E BEFORE LootLoop.Step() runs on the same tick (plant is not yet armed).
        rig.Kiln.Run(() => Events.Post(playerE));
        Assert.False(playerE.Canceled);

        // Same tick (before AdvanceGuardTick): Auto Loot scans -> ShouldWait sees _recentPlayer for this tick!
        rig.LoopRig.ScanAfter(100);
        Assert.Empty(rig.TakeInjectedLoots());
    }

    [Fact]
    public void Hot_path_LootEvent_guard_allocates_zero_bytes()
    {
        using var rig = new RaceRig();
        var plant = rig.AddPlant(LoopRig.Bush, offerId: 5);
        rig.LoopRig.ScanAfter(100);
        rig.DrainInteracts();
        rig.LoopRig.ScanAfter(100);
        var first = Assert.Single(rig.TakeInjectedLoots());
        rig.RunStep(first);   // plant is now Taken

        // Pre-build a LootEvent to measure GuardLoot alone.
        var dup = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 6, bypass: false, injected: false);
        // Warm up JIT / dictionary.
        rig.LoopRig.Loop.GuardLoot(dup);

        var dup2 = rig.MakeLoot(rig.LoopRig.Player, plant.Id, offerId: 6, bypass: false, injected: false);
        var before = GC.GetAllocatedBytesForCurrentThread();
        rig.LoopRig.Loop.GuardLoot(dup2);
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.True(dup2.Canceled);
        Assert.Equal(0, after - before);
    }
}
