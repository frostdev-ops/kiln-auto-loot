// SPDX-License-Identifier: MIT
// 0.2.21: salvage destroys items, so the automatic rules take only gear the server can name exactly as world loot: a
// piece in the result of Auto Loot's own slot move, or a piece of world loot the player opened or looted, followed by
// entity and stamp into their inventories. Nothing is guessed from the slot a pickup landed in, and a piece another mod
// replaced as it landed (Loot Leveler's copy) is left to the player; Kiln 0.2.0-dev.32.11's items-received event adds
// gear picked up loose from the ground, never gear a mod gives. The rules see each piece once, after it settled, and
// only while salvage still runs; a piece that went through once never comes in again. Gear out of a chest or corpse is
// only ever marked. In 0.2.21 every rule only marks (AutoSalvage is off): nothing is destroyed without the player's own
// salvage. The ground loot machinery behind the switch is tested with it on (Rig future: what Kiln is to add): only gear
// the game made at a pickup from the ground, from a loose item Kiln says the game made, could be salvaged by a rule,
// only with Kiln's checked take, and only while nothing else happened to that very piece.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class SalvageIntakeTests
{
    private static readonly EntityId Player = new(1), Chest = new(77);
    private static readonly EntityId Loose = new(4242);       // the loose item on the ground a pickup comes from
    private const uint Sword = 9, NextSword = 19, Ring = 10;   // NextSword: Loot Leveler's next tier of the same kind
    private const ulong Landed = 0x3_0000_0500;               // the backpack slot the sword lands in
    private const ulong Other = 0x3_0000_0600;                // another backpack slot
    private const uint Looted = 500, Copy = 501;               // the looted sword's item entity, and its copy's
    private const uint Own = 900;                              // a sword of the player's own
    private static ItemKey K(uint entity, ulong stamp = 1) => new(new EntityId(entity), stamp);

    private sealed class FakeReads : ISalvageReads
    {
        private readonly Dictionary<EntityId, Dictionary<ulong, SalvageItem>> _bags = new();   // each player's gear by slot
        public readonly Dictionary<EntityId, List<ItemKey>> Containers = new();               // world loot's gear

        /// <summary>A player's gear by slot (the test's player by default).</summary>
        public Dictionary<ulong, SalvageItem> Bag(EntityId? who = null)
        {
            var p = who ?? Player;
            if (!_bags.TryGetValue(p, out var bag)) _bags[p] = bag = new();
            return bag;
        }

        public Dictionary<ulong, SalvageItem> Slots => Bag();

        public void Put(ulong slot, uint item, uint entity, ulong stamp = 1, int rarity = 2, EntityId? who = null) =>
            Bag(who)[slot] = new SalvageItem(who ?? Player, slot, new EntityId(entity), item, 5, rarity, SalvageBlock.None, 10, "#" + item,
                stamp);

        public void Take(uint entity, EntityId? who = null)
        {
            var bag = Bag(who);
            foreach (var (slot, s) in bag.ToList())
                if (s.ItemEntity.Value == entity) bag.Remove(slot);
        }

        public SalvageItem? Read(EntityId player, EntityId itemEntity) =>
            Bag(player).Values.Where(s => s.ItemEntity == itemEntity).Select(s => (SalvageItem?)s).FirstOrDefault();

        public IReadOnlyCollection<ItemKey> CarriedKeys(EntityId player) => Bag(player).Values.Select(s => s.Key).ToHashSet();

        public IReadOnlyList<ItemKey> GearKeysIn(EntityId container) => Containers.GetValueOrDefault(container) ?? [];

        public Func<ItemKey, bool?> AliveIs = _ => true;   // Kiln's answer: does this very item still exist?
        public bool? Alive(ItemKey item) => AliveIs(item);

        /// <summary>The server restarts: every item gets a new stamp (Kiln's stamps are per process).</summary>
        public void Restart(ulong by = 100)
        {
            foreach (var bag in _bags.Values)
                foreach (var (slot, item) in bag.ToList()) bag[slot] = item with { Stamp = item.Stamp + by };
            foreach (var list in Containers.Values)
                for (var i = 0; i < list.Count; i++) list[i] = list[i] with { Stamp = list[i].Stamp + by };
        }
    }

    /// <summary>SalvageServer's glue around the intake: Auto Loot's move results (MovedIn), world loot opened or looted
    /// (Follow), the pickup notice (Arrived: look now), and every 250 ms the hand watch (each 500 ms) and the rules on
    /// settled gear, which mark it here (a rule that takes all gear, action Mark, or Salvage).</summary>
    private sealed class Rig
    {
        public readonly FakeClock Clock = new() { NowMs = 1_000_000 };
        public readonly FakeReads Reads;
        public readonly List<string> Log = [];
        public readonly List<ItemKey> Marked = [], Salvaged = [];
        public readonly List<string> Calls = [];                   // "mark 500", "salvage 500" in the order the rules ran them
        public bool Atomic = true;                                 // Kiln's checked take runs here (CheckedTakes.Available)
        public bool Auto;                                          // automatic salvage (AutoSalvage.On: off in 0.2.21)
        public LooseSource KilnSays;                               // Kiln's word on who made a pickup's loose item
        public readonly ModSpawns Spawns;                          // what mods spawned through Kiln
        public readonly SalvageSettle Settle;
        public readonly SalvageIntake Intake;
        public readonly SalvageAutoRules Rules;
        public SalvageReady Ready = SalvageReady.Ready;
        public readonly PersonalSettings Settings = new() { SalvageRules = "all:legendary", SalvageRuleAction = SalvageAction.Mark };
        private long _nextLookMs;

        /// <param name="world">The world of an earlier session (after FakeReads.Restart): its items as they lie.</param>
        /// <param name="future">Automatic salvage on, and Kiln names the game as the maker of a pickup's loose item: the
        /// ground loot machinery as a later release may switch it on. Off: as 0.2.21 ships (every rule marks, every
        /// pickup's loose item is of unknown origin).</param>
        public Rig(FakeReads? world = null, bool future = false)
        {
            Auto = future ? true : AutoSalvage.On;
            KilnSays = future ? LooseSource.Game : LooseSource.Unknown;
            Reads = world ?? new FakeReads();
            Settle = new SalvageSettle(Clock);
            Intake = new SalvageIntake(Reads, Settle, new SalvageHandTakes(Clock), Log.Add);
            Spawns = new ModSpawns(Clock);
            Rules = new SalvageAutoRules(Intake, () => Ready, _ => Settings, i => i == Ring ? SalvageKind.Rings : SalvageKind.Weapons,
                (_, item) =>
                {
                    Marked.Add(item.Key);
                    Calls.Add($"mark {item.ItemEntity.Value}");
                },
                (_, item) =>
                {
                    Salvaged.Add(item.Key);
                    Calls.Add($"salvage {item.ItemEntity.Value}");
                }, () => SalvageAutoRules.Off(Auto, Atomic), Log.Add);
        }

        /// <summary>The loop sends a move: the history's mark it carries (GearMove.Before).</summary>
        public ulong Send() => Intake.Mark;

        /// <summary>The result of Auto Loot's slot move names this piece. <paramref name="sent"/>: what <see cref="Send"/>
        /// gave as the loop sent the move; by default it went out before anything the test did.</summary>
        public void MoveResult(uint entity = Looted, ulong stamp = 1, uint item = Sword, ulong slot = Landed, ulong? sent = null,
            EntityId? who = null)
        {
            var gear = new MovedGear(new EntityId(entity), item, slot, stamp);
            Intake.Moved(new GearMove(who ?? Player, Chest, true, [gear], sent ?? 0), gear, "auto loot");
        }

        /// <summary>A loot interaction with world loot, before the game moves anything.</summary>
        public void Loot(EntityId host, params ItemKey[] gear)
        {
            Reads.Containers[host] = [.. gear];
            Intake.Source(Player, host, "looted");
        }

        /// <summary>A chest's screen opened again on what it holds now.</summary>
        public void Reopen(EntityId host, EntityId? who = null) => Intake.Source(who ?? Player, host, "opened");

        /// <summary>The sim step now (TickInfo.Step): one per 16 ms of <see cref="Clock"/>.</summary>
        public ulong StepNow => (ulong)(Clock.NowMs / 16);

        /// <summary>Kiln's items-received event (Kiln 0.2.0-dev.32.11) names this piece, committed in the step before
        /// this one (it is posted in the next step's Pre), as SalvageServer.Received passes it on. The loose item a pickup
        /// came from is <see cref="Loose"/> unless the test names another.</summary>
        public void Received(uint entity, ulong stamp = 1, ReceivedFrom kind = ReceivedFrom.World, string? mod = null, ulong? step = null,
            EntityId? who = null, EntityId? source = null, LooseSource? origin = null)
        {
            var r = new ReceivedItem(who ?? Player, K(entity, stamp), kind, source ?? Loose, true, mod, step ?? StepNow - 1,
                origin ?? KilnSays);
            Intake.Receive(r.Player, r.Item, r.Step, ReceivedEvents.How(r), ReceivedEvents.SourceOf(r, Spawns));
        }

        /// <summary>A rule's queued salvage asks right before its take: still ground loot of this player's?</summary>
        public bool MaySalvage(uint entity = Looted, ulong stamp = 1, EntityId? who = null) =>
            Intake.MaySalvage(who ?? Player, K(entity, stamp));

        /// <summary>SalvageServer's tick notes what the player carries (every 500 ms).</summary>
        public void Note(EntityId? who = null) => Intake.Note(who ?? Player, StepNow);

        /// <summary>The game's pickup notice: it names no item entity; the followed loot is looked for at once.</summary>
        public void Notice()
        {
            if (Intake.Watching(Player)) Intake.Look(Player);
        }

        public void Step(long ms = 16) => Clock.NowMs += ms;

        public void SettleFor(long ms)
        {
            for (long t = 0; t < ms; t += 250)
            {
                Clock.NowMs += 250;
                if (Clock.NowMs >= _nextLookMs)
                {
                    _nextLookMs = Clock.NowMs + 500;
                    if (Intake.Watching(Player)) Intake.Look(Player);
                    Intake.Sweep();
                }
                Rules.Settle();
            }
        }

        public void SettleAll() => SettleFor(SalvageSettle.SettleMs + 6000);
    }

    // ---------------------------------------------------------------- what the rules take

    [Fact]
    public void A_piece_the_move_result_names_goes_to_the_rules_once_after_it_settled()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult();
        rig.SettleFor(SalvageSettle.SettleMs - 250);
        Assert.Empty(rig.Marked);                                  // another mod may still change it
        rig.SettleAll();
        rig.MoveResult();                                          // the same piece again: once
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains("rule marks #9") && l.Contains("(auto loot)"));
    }

    [Fact]
    public void Gear_of_world_loot_followed_into_the_bag_goes_to_the_rules_once()
    {
        var rig = new Rig();
        rig.Reads.Put(Other, Sword, Own);                          // carried before: never this loot
        rig.Loot(Chest, K(Looted), K(600), K(Own));                // Auto Loot's loot-all (or the player's E)
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Reads.Put(0x3_0000_0700, Ring, 600);
        rig.Notice();                                              // the loot-all's pickup notices
        rig.MoveResult();                                          // and the same piece named by a move: once
        rig.SettleAll();
        Assert.Equal([K(Looted), K(600)], rig.Marked.OrderBy(k => k.Entity.Value));
    }

    [Fact]
    public void A_late_report_for_gear_the_rules_already_took_adds_nothing()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult();
        rig.SettleAll();
        rig.Loot(Chest, K(Looted));
        rig.Notice();
        rig.MoveResult();
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Fact]
    public void A_looted_piece_another_mod_replaced_as_it_landed_is_left_to_the_player()
    {
        // Loot Leveler swaps the sword for its next tier before the move's result is read, or before it settles: the
        // copy cannot be told apart from the player's own gear for sure, so the rules take neither
        var rig = new Rig();
        rig.Reads.Put(Landed, NextSword, Copy);
        rig.MoveResult();
        rig.Reads.Put(Other, Sword, 600);
        rig.MoveResult(600, slot: Other);
        rig.Step(500);
        rig.Reads.Put(Other, NextSword, 601);                      // swapped while it settles
        rig.SettleAll();
        Assert.Empty(rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains("left before it settled"));
    }

    // ---------------------------------------------------------------- the 0.2.21 review: nothing owned, nothing guessed

    [Fact]
    public void An_independent_sword_landing_in_a_left_piece_s_slot_waits_its_own_time()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult();                                          // sword A at 0 ms
        rig.Step(100);
        rig.Reads.Put(Landed, NextSword, Copy);                    // Loot Leveler replaces A
        rig.SettleFor(1250);
        rig.Reads.Put(Landed, Sword, 777);                         // sword B, of A's kind and rarity, at about 1400 ms
        rig.MoveResult(777);
        rig.SettleFor(SalvageSettle.SettleMs - 250);
        Assert.Empty(rig.Marked);                                  // not A's deadline: B settles on its own
        rig.SettleFor(500);
        Assert.Equal([K(777)], rig.Marked);
        rig.Reads.Put(Landed, NextSword, 778);                     // B's own later copy
        rig.SettleAll();
        Assert.Equal([K(777)], rig.Marked);
    }

    [Fact]
    public void A_thrown_away_item_s_id_on_new_loot_leaves_nothing_behind()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted, stamp: 1);
        rig.Reads.Take(Looted);                                    // the player trashed sword 500 (stamp 1)
        rig.Step(100);
        rig.Reads.Put(Landed, NextSword, Copy);                    // a new sword got id 500 (stamp 2) and was replaced
        rig.MoveResult(Looted, stamp: 2);                          // before its move's result was read
        rig.SettleFor(7000);
        Assert.Empty(rig.Marked);                                  // no copy is guessed, then or later
        rig.Reads.Put(Other, Sword, Looted, stamp: 3);             // id 500 once more, on loot that stays
        rig.MoveResult(Looted, stamp: 3, slot: Other);
        rig.SettleAll();
        Assert.Equal([K(Looted, 3)], rig.Marked);
    }

    [Fact]
    public void A_pickup_notice_never_takes_what_sits_in_the_slot_now()
    {
        var rig = new Rig();
        rig.Loot(Chest, K(Looted));
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Reads.Take(Looted);                                    // the looted sword leaves the slot
        rig.Reads.Put(Landed, Sword, Own);                         // and the player puts their own sword there
        rig.Notice();                                              // the notice names item 9 in that slot, no entity
        rig.SettleAll();
        Assert.Empty(rig.Marked);
    }

    [Fact]
    public void Gear_from_private_storage_in_the_landing_slot_is_never_the_moved_piece()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);                      // the move lands
        rig.Reads.Take(Looted);                                    // the sword goes into the player's own chest
        rig.Reads.Put(Landed, Sword, Own);                         // and their own sword comes out of it, into that slot
        rig.MoveResult();                                          // then the move's result is read
        rig.SettleAll();
        Assert.Empty(rig.Marked);
        Assert.DoesNotContain(rig.Log, l => l.Contains("replaced"));
    }

    [Fact]
    public void An_item_that_gets_a_waiting_piece_s_id_is_not_that_piece()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted, stamp: 1);
        rig.MoveResult(stamp: 1);
        rig.Step(100);
        rig.Reads.Take(Looted);
        rig.Reads.Put(Other, Ring, Looted, stamp: 2);              // a crafted ring got id 500 while the sword settled
        rig.SettleAll();
        Assert.Empty(rig.Marked);
    }

    [Fact]
    public void A_new_item_that_gets_a_ruled_item_s_id_meets_the_rules()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted, stamp: 1);
        rig.MoveResult(stamp: 1);
        rig.SettleAll();
        rig.Reads.Take(Looted);                                    // salvaged: the game frees the id
        rig.Reads.Put(Other, Sword, Looted, stamp: 2);             // and hands it to the next sword Auto Loot moves
        rig.MoveResult(stamp: 2, slot: Other);
        rig.SettleAll();
        Assert.Equal([K(Looted, 1), K(Looted, 2)], rig.Marked);
    }

    [Theory]
    [InlineData(SalvageAction.Mark)]
    [InlineData(SalvageAction.Salvage)]
    public void Salvage_stopping_while_gear_settles_marks_nothing_and_queues_no_salvage(SalvageAction action)
    {
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = action;
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult();                                          // arrived while salvage runs
        rig.Step(500);
        rig.Ready = SalvageReady.Off;                              // the server switched it off (or: a calibration mismatch)
        rig.SettleAll();
        Assert.Empty(rig.Marked);
        Assert.Empty(rig.Salvaged);
        Assert.Contains(rig.Log, l => l.Contains("salvage is Off now"));
        rig.Ready = SalvageReady.Ready;
        rig.SettleAll();
        Assert.Empty(rig.Marked);                                  // it does not come back later either
        Assert.Empty(rig.Salvaged);
    }

    [Fact]
    public void While_salvage_runs_the_rule_s_action_is_taken()
    {
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted);                                      // picked up loose from the ground
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Salvaged);
        // marked first: a take that does not run (a gem in it by then, gone through a chest) leaves it marked
        Assert.Equal([$"mark {Looted}", $"salvage {Looted}"], rig.Calls);
    }

    // ---------------------------------------------------------------- the rules' steps

    [Theory]
    [InlineData(SalvageReady.Off)]
    [InlineData(SalvageReady.Mismatch)]
    [InlineData(SalvageReady.NoItemData)]
    public void Gear_that_settles_after_salvage_stopped_is_neither_marked_nor_salvaged(SalvageReady ready)
    {
        var rules = SalvageRules.Parse("weapons:epic");
        var item = new SalvageItem(Player, Landed, new EntityId(Looted), Sword, 5, 2, SalvageBlock.None, 10, "#9", 1);
        const SalvageOrigin ground = SalvageOrigin.Ground;
        Assert.Equal(RuleStep.Salvage, SalvageRuling.Decide(SalvageReady.Ready, item, rules, SalvageKind.Weapons, SalvageAction.Salvage, ground, true));
        Assert.Equal(RuleStep.Mark, SalvageRuling.Decide(SalvageReady.Ready, item, rules, SalvageKind.Weapons, SalvageAction.Mark, ground, true));
        Assert.Equal(RuleStep.NotReady, SalvageRuling.Decide(ready, item, rules, SalvageKind.Weapons, SalvageAction.Salvage, ground, true));
        Assert.Equal(RuleStep.NotReady, SalvageRuling.Decide(ready, item, rules, SalvageKind.Weapons, SalvageAction.Mark, ground, true));
    }

    [Fact]
    public void The_rules_steps_are_as_before_when_salvage_runs()
    {
        var rules = SalvageRules.Parse("weapons:rare");
        SalvageItem Item(int rarity, SalvageBlock block) => new(Player, Landed, new EntityId(Looted), Sword, 5, rarity, block, 10, "#9", 1);
        const SalvageOrigin ground = SalvageOrigin.Ground;
        Assert.Equal(RuleStep.Blocked, SalvageRuling.Decide(SalvageReady.Ready, Item(2, SalvageBlock.Kept), rules, SalvageKind.Weapons, SalvageAction.Salvage, ground, true));
        Assert.Equal(RuleStep.NoRule, SalvageRuling.Decide(SalvageReady.Ready, Item(3, SalvageBlock.None), rules, SalvageKind.Weapons, SalvageAction.Salvage, ground, true));
        Assert.Equal(RuleStep.MarkOnBar, SalvageRuling.Decide(SalvageReady.Ready, Item(2, SalvageBlock.Elsewhere), rules, SalvageKind.Weapons, SalvageAction.Salvage, ground, true));
    }

    [Fact]
    public void A_rule_that_salvages_only_marks_gear_out_of_a_chest_or_corpse()
    {
        var rules = SalvageRules.Parse("weapons:rare");
        var item = new SalvageItem(Player, Landed, new EntityId(Looted), Sword, 5, 2, SalvageBlock.None, 10, "#9", 1);
        Assert.Equal(RuleStep.Mark, SalvageRuling.Decide(SalvageReady.Ready, item, rules, SalvageKind.Weapons, SalvageAction.Salvage, SalvageOrigin.Container, true));
        Assert.Equal(RuleStep.Mark, SalvageRuling.Decide(SalvageReady.Ready, item, rules, SalvageKind.Weapons, SalvageAction.Salvage, default, true));
        Assert.Equal(RuleStep.Salvage, SalvageRuling.Decide(SalvageReady.Ready, item, rules, SalvageKind.Weapons, SalvageAction.Salvage, SalvageOrigin.Ground, true));
    }

    // ---------------------------------------------------------------- Kiln 0.2.0-dev.32.11's items-received event

    [Fact]
    public void Without_the_event_a_ground_pickup_is_left_and_with_it_it_is_ruled()
    {
        // Kiln 0.2.0-dev.32.10 or older: a loose sword picked up from the ground comes with a pickup notice only, which
        // names no item entity, so the rules leave it (as before)
        var older = new Rig();
        older.Reads.Put(Landed, Sword, Looted);
        older.Notice();
        older.SettleAll();
        Assert.Empty(older.Marked);
        // Kiln 0.2.0-dev.32.11: the event names that very sword
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Notice();
        rig.Step();
        rig.Received(Looted);
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains("rule marks #9") && l.Contains("(pickup)"));
    }

    [Fact]
    public void A_ground_pickup_is_ruled_once()
    {
        var rig = new Rig();
        rig.Note();                                                // the bag before: nothing of it
        rig.Step(500);
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted);
        rig.Received(Looted);                                      // the same piece again while it settles
        rig.Note();
        rig.SettleAll();
        rig.Received(Looted, step: rig.StepNow);                   // and once more after it was ruled
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Fact]
    public void A_ground_pickup_meets_the_rule_s_salvage_action_too()
    {
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted);
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Salvaged);
    }

    [Theory]
    [InlineData(2)]   // the copy keeps the looted piece's rarity
    [InlineData(3)]   // or the copy's rarity changed
    public void A_copy_Loot_Leveler_hands_over_is_left_to_the_player(int copyRarity)
    {
        // its give says who gave the copy, not which piece it replaced: left until Kiln links the two
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult();                                          // Auto Loot moves the sword out of a corpse
        rig.Step(100);
        rig.Reads.Take(Looted);                                    // Loot Leveler swaps it for its levelled copy
        rig.Reads.Put(Landed, NextSword, Copy, stamp: 4, rarity: copyRarity);
        rig.Step();
        rig.Received(Copy, stamp: 4, kind: ReceivedFrom.Created, mod: "loot-leveler");
        rig.SettleAll();
        Assert.Empty(rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains($"gear {Looted} (auto loot) left before it settled"));
    }

    [Theory]
    [InlineData("some-other-mod", ReceivedFrom.Created)]
    [InlineData("some-other-mod", ReceivedFrom.World)]
    [InlineData("kiln", ReceivedFrom.Created)]
    public void Gear_another_mod_gives_is_left_to_the_player(string mod, ReceivedFrom kind)
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted, kind: kind, mod: mod);
        rig.SettleAll();
        Assert.Empty(rig.Marked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_same_piece_through_its_move_result_and_through_the_event_is_ruled_once(bool eventFirst)
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        if (eventFirst) rig.Received(Looted);
        rig.MoveResult();
        if (!eventFirst) rig.Received(Looted);
        rig.SettleAll();
        rig.Received(Looted, step: rig.StepNow);                   // a late event for the ruled piece
        rig.MoveResult();                                          // and a late result
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Fact]
    public void Auto_Loot_s_own_move_seen_through_the_event_is_ruled_once_by_its_result()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted, kind: ReceivedFrom.Inventory, mod: "kiln-auto-loot");
        rig.MoveResult();
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains("(auto loot)"));
    }

    [Fact]
    public void An_event_naming_an_item_the_player_carried_before_is_never_ruled()
    {
        var rig = new Rig();
        rig.Reads.Put(Other, Sword, Own);                          // the player's own sword
        rig.Note();                                                // seen in their bag
        rig.Step(500);
        rig.Reads.Take(Own);                                       // it leaves (a chest, another player)
        rig.Step(500);
        rig.Reads.Put(Landed, Sword, Own);                         // and comes back as the same item
        rig.Step();
        rig.Received(Own);                                         // named as a pickup
        rig.Received(Own, kind: ReceivedFrom.Created, mod: "loot-leveler");   // or as Loot Leveler's
        rig.SettleAll();
        Assert.Empty(rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains($"gear {Own} (pickup) was carried before"));
    }

    [Fact]
    public void A_sighting_in_the_event_s_own_step_rejects_it()
    {
        // the tick's note in the commit's own step may have come before it or after it: fail safe, the piece is left
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        var committed = rig.StepNow;
        rig.Note();                                                // the commit's own step
        rig.Step();
        rig.Received(Looted, step: committed);
        rig.SettleAll();
        Assert.Empty(rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains($"gear {Looted} (pickup) was carried before"));
    }

    [Fact]
    public void A_sighting_after_the_event_s_step_is_no_proof_of_ownership()
    {
        // the event is posted in the step after its commit; the tick's note there already sees the new piece
        var rig = new Rig();
        var committed = rig.StepNow;
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Note();                                                // the next step, before the event's handler
        rig.Received(Looted, step: committed);
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Fact]
    public void An_event_for_a_piece_that_left_before_it_is_read_takes_nothing()
    {
        var rig = new Rig();
        rig.Step();
        rig.Received(Looted);                                      // the event names a sword no longer carried
        rig.Reads.Put(Landed, Sword, Looted, stamp: 2);            // and a new item gets its id
        rig.SettleAll();
        Assert.Empty(rig.Marked);
    }

    // ---------------------------------------------------------------- 0.2.21 review: a second source, history, reused ids

    [Fact]
    public void Gear_dragged_out_of_one_chest_before_another_is_looted_still_meets_the_rules()
    {
        var rig = new Rig();
        rig.Loot(Chest, K(Looted));                                // chest A's screen
        rig.Reads.Put(Landed, Sword, Looted);                      // its sword dragged in: no pickup notice
        rig.Loot(new EntityId(78), K(600));                        // chest B looted before the next look
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Fact]
    public void A_player_who_leaves_and_comes_back_keeps_the_history_of_their_gear()
    {
        var rig = new Rig();
        rig.Reads.Put(Other, Sword, Own);
        rig.Note();
        rig.Intake.Forget(Player);                                 // they leave and join again
        rig.Step(500);
        rig.Reads.Take(Own);
        rig.Step(500);
        rig.Reads.Put(Landed, Sword, Own);                         // the same item comes back
        rig.Step();
        rig.Received(Own);
        rig.SettleAll();
        Assert.Empty(rig.Marked);
        Assert.Equal(1, rig.Intake.Remembered);
    }

    [Fact]
    public void A_salvaged_item_s_history_ends()
    {
        var rig = new Rig();
        rig.Reads.Put(Other, Sword, Own);
        rig.Reads.Put(Landed, Ring, 600);
        rig.Note();
        rig.Intake.Destroyed(K(Own));
        Assert.Equal(1, rig.Intake.Remembered);
    }

    [Fact]
    public void A_named_piece_whose_id_already_names_another_item_is_never_taken()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Ring, Looted, stamp: 2);             // sword 500 (stamp 1) is gone; a crafted ring got id 500
        rig.MoveResult(stamp: 1);                                  // the move result names the sword
        rig.Step();
        rig.Received(Looted, stamp: 1);                            // and so does a pickup event
        rig.SettleAll();
        Assert.Empty(rig.Marked);
    }

    // ---------------------------------------------------------------- 0.2.21 review: once through, never again; bounded

    [Fact]
    public void A_ruled_piece_that_comes_back_through_world_loot_is_turned_away()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult();
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
        rig.Reads.Take(Looted);                                    // the player puts it into a world chest
        rig.Loot(Chest, K(Looted));                                // and Auto Loot empties that chest again
        rig.Reads.Put(Other, Sword, Looted);
        rig.MoveResult(slot: Other);
        rig.Notice();
        Assert.False(rig.Settle.Waiting(Player, K(Looted)));       // turned away at the door
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
        Assert.Single(rig.Log, l => l.Contains("rule marks"));
    }

    [Fact]
    public void A_piece_that_left_before_it_settled_never_comes_in_again()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult();
        rig.Step(100);
        rig.Reads.Take(Looted);                                    // moved away before it settled
        rig.SettleAll();
        rig.Reads.Put(Other, Sword, Looted);                       // and back through world loot later
        rig.MoveResult(slot: Other);
        Assert.False(rig.Settle.Waiting(Player, K(Looted)));       // turned away at the door
        rig.SettleAll();
        Assert.Empty(rig.Marked);
    }

    [Fact]
    public void What_the_intake_remembers_stays_bounded_by_the_items_alive()
    {
        // ids handed out one after another, never again; every item but the player's own sword is destroyed outside
        // Auto Loot (trashed by hand, eaten by another mod) or unloaded when its holder leaves
        var rig = new Rig();
        var alive = new HashSet<ItemKey> { K(Own) };
        rig.Reads.AliveIs = k => alive.Contains(k);
        rig.Reads.Put(Other, Sword, Own);
        rig.Note();
        uint next = 10_000;
        var most = 0;
        for (var round = 0; round < 300; round++)
        {
            var loot = next++;                                     // world loot: ruled, then trashed by hand
            rig.Reads.Put(Landed, Sword, loot);
            alive.Add(K(loot));
            rig.MoveResult(loot);
            rig.Step();
            rig.Note();
            rig.SettleFor(SalvageSettle.SettleMs);
            rig.Reads.Take(loot);
            alive.Remove(K(loot));
            var visit = next++;                                    // gear carried during a visit, unloaded when they leave
            rig.Reads.Put(0x3_0000_0700, Ring, visit);
            alive.Add(K(visit));
            rig.Step();
            rig.Note();
            rig.Reads.Take(visit);
            alive.Remove(K(visit));
            rig.Intake.Forget(Player);
            rig.Intake.Sweep();
            most = Math.Max(most, rig.Intake.Remembered);
        }
        rig.Intake.Sweep();
        Assert.True(most <= 6, $"remembered up to {most}");
        Assert.Equal(1, rig.Intake.Remembered);                    // the sword alive all along, never aged out
        rig.Reads.Take(Own);
        rig.Reads.Put(Landed, Sword, Own);
        rig.Step();
        rig.Received(Own);                                         // it still reads as theirs
        rig.SettleAll();
        Assert.Equal(300, rig.Marked.Count);
        Assert.DoesNotContain(K(Own), rig.Marked);
    }

    // ---------------------------------------------------------------- 0.2.21 review: owned gear back out of world loot

    [Fact]
    public void Own_gear_put_into_world_loot_and_moved_back_by_Auto_Loot_is_never_ruled()
    {
        var rig = new Rig();
        rig.Reads.Put(Other, Sword, Own);                          // the player's own sword
        rig.Note();                                                // seen in their bag
        rig.Step(500);
        rig.Reads.Take(Own);                                       // they put it into a world chest
        rig.Step(500);
        var sent = rig.Send();                                     // Auto Loot sends the move out of that chest
        rig.Step();
        rig.Reads.Put(Landed, Sword, Own);                         // Kiln runs it in the next step
        rig.Note();
        rig.MoveResult(Own, sent: sent);
        rig.SettleAll();
        Assert.Empty(rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains($"gear {Own} (auto loot) was carried before"));
    }

    [Fact]
    public void Own_gear_put_into_world_loot_and_taken_back_by_hand_is_never_ruled()
    {
        var rig = new Rig();
        rig.Reads.Put(Other, Sword, Own);
        rig.Note();
        rig.Step(500);
        rig.Reads.Take(Own);                                       // into a world chest
        rig.Step(500);
        rig.Loot(Chest, K(Own), K(Looted));                        // the player opens it: their sword and real loot
        rig.Reads.Put(Landed, Sword, Own);                         // both dragged out (no pickup notice)
        rig.Reads.Put(Other, Sword, Looted);
        rig.Step();
        rig.Note();                                                // a sighting of the loot after it arrived
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);                     // the loot meets the rules, their sword never
        Assert.Contains(rig.Log, l => l.Contains("except 1 carried before"));
    }

    [Fact]
    public void Loot_seen_in_the_bag_before_its_move_result_is_read_still_meets_the_rules()
    {
        var rig = new Rig();
        var sent = rig.Send();
        rig.Step();
        rig.Reads.Put(Landed, Sword, Looted);                      // the move ran
        rig.Note();                                                // the tick's note sees it first
        rig.Step();
        rig.MoveResult(sent: sent);                                // then its result is read
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Fact]
    public void Own_gear_received_since_the_last_note_is_theirs_when_it_comes_back_out_of_world_loot()
    {
        var rig = new Rig();
        rig.Reads.Put(Other, Sword, Own);
        rig.Step();
        rig.Received(Own, kind: ReceivedFrom.Created);             // crafted: Kiln's event, no note yet
        rig.Reads.Take(Own);                                       // straight into a world chest
        var sent = rig.Send();
        rig.Step();
        rig.Reads.Put(Landed, Sword, Own);
        rig.MoveResult(Own, sent: sent);
        rig.SettleAll();
        Assert.Empty(rig.Marked);
    }

    [Theory]
    [InlineData(ReceivedFrom.Inventory, 1u)]      // out of the player's own grave (their death drop)
    [InlineData(ReceivedFrom.Inventory, 2u)]      // straight out of another player's inventories
    [InlineData(ReceivedFrom.Inventory, 4243u)]   // out of another player's grave
    [InlineData(ReceivedFrom.Unknown, 4243u)]     // moved in, nothing says from where
    public void A_death_drop_or_another_player_s_gear_never_meets_the_rules(ReceivedFrom kind, uint from)
    {
        // Enshrouded has no drop to the ground: a death drop is a grave (an inventory), and gear changes hands through
        // inventories only; none of it is world loot
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Reads.Put(Landed, Sword, Own);
        rig.Step();
        rig.Received(Own, kind: kind, source: new EntityId(from));
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
        Assert.Empty(rig.Marked);
    }

    [Fact]
    public void A_pickup_that_names_no_loose_item_is_no_ground_pickup()
    {
        // Kiln says World only with the entity the game made the item from: without one it is not taken for a pickup
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted, source: EntityId.None);
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
        Assert.Empty(rig.Marked);
    }

    // ---------------------------------------------------------------- 0.2.21 review: a player leaves while gear settles

    [Fact]
    public void A_piece_waiting_when_its_player_leaves_never_comes_in_again()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult();                                          // looted, waiting out the settle time
        rig.Step(100);
        rig.Reads.Take(Looted);                                    // put into a world chest
        rig.Intake.Forget(Player);                                 // and the player disconnects
        rig.Step(60_000);
        rig.Intake.Sweep();                                        // the sword lives on in the chest: remembered
        Assert.Equal(1, rig.Intake.Remembered);
        rig.Loot(Chest, K(Looted));                                // back: they loot that chest
        rig.Reads.Put(Other, Sword, Looted);
        rig.MoveResult(slot: Other);                               // or Auto Loot moves it out
        rig.Notice();
        Assert.False(rig.Settle.Waiting(Player, K(Looted)));       // turned away at the door
        rig.SettleAll();
        Assert.Empty(rig.Marked);
        rig.Reads.AliveIs = _ => false;                            // once it is gone, its record goes too
        rig.Intake.Sweep();
        Assert.Equal(0, rig.Intake.Remembered);
    }

    // ---------------------------------------------------------------- 0.2.21 review: a watch outlives a change of hands

    private static readonly EntityId Second = new(2);   // another player in the world

    [Fact]
    public void A_piece_another_player_took_and_put_back_is_let_go_by_an_old_watch()
    {
        var rig = new Rig();
        rig.Loot(Chest, K(Looted));                                // A opens the chest: the sword is followed
        rig.Reads.Put(Other, Sword, Looted, who: Second);          // B takes it
        rig.Step();
        rig.Received(Looted, kind: ReceivedFrom.Inventory, who: Second);   // Kiln's event: B has it
        rig.Reads.Take(Looted, who: Second);                       // B puts it back
        rig.Step(500);
        rig.Reopen(Chest);                                         // A opens it again within the watch's 2 minutes
        Assert.Contains(rig.Log, l => l.Contains("except 1 carried before"));
        rig.Reads.Put(Landed, Sword, Looted);                      // and takes it
        rig.Notice();
        rig.SettleAll();
        Assert.Empty(rig.Marked);
    }

    [Fact]
    public void A_piece_another_player_was_seen_with_is_let_go_by_a_watch_still_open()
    {
        // an older Kiln (no event): the tick's note sees it in B's bag; A never opens the chest again
        var rig = new Rig();
        rig.Loot(Chest, K(Looted));
        rig.Reads.Put(Other, Sword, Looted, who: Second);
        rig.Step(500);
        rig.Note(Second);
        rig.Reads.Take(Looted, who: Second);
        rig.Step(500);
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Notice();
        rig.SettleAll();
        Assert.Empty(rig.Marked);
    }

    [Fact]
    public void A_piece_the_player_took_and_put_back_before_it_settled_never_comes_in_again()
    {
        var rig = new Rig();
        rig.Loot(Chest, K(Looted));
        rig.Reads.Put(Landed, Sword, Looted);                      // taken out by hand
        rig.Step();
        rig.Received(Looted, kind: ReceivedFrom.Inventory);        // Kiln's event, before the next look
        rig.Reads.Take(Looted);                                    // and put back at once
        rig.SettleAll();
        rig.Reopen(Chest);
        rig.Reads.Put(Landed, Sword, Looted);                      // taken again
        rig.Notice();
        rig.SettleAll();
        Assert.Empty(rig.Marked);
    }

    [Fact]
    public void Gear_followed_out_of_one_chest_and_seen_in_the_bag_still_arrives_when_another_is_opened()
    {
        var rig = new Rig();
        rig.Loot(Chest, K(Looted));                                // chest A
        rig.Reads.Put(Landed, Sword, Looted);                      // dragged in, no notice
        rig.Step();
        rig.Received(Looted, kind: ReceivedFrom.Inventory);        // Kiln's event sees it in the bag
        rig.Loot(new EntityId(78), K(600));                        // chest B
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
    }

    // ---------------------------------------------------------------- 0.2.21 review: a move's own event

    [Fact]
    public void A_move_Kiln_runs_in_the_step_it_was_sent_is_not_turned_away_by_its_own_event()
    {
        // Kiln may run a move sent in a step's Pre in that same step; its items-received event comes before the
        // move's answer, which the scheduler posts later
        var rig = new Rig();
        var step = rig.StepNow;
        var sent = rig.Send();                                     // the loop sends the move
        rig.Reads.Put(Landed, Sword, Looted);                      // it commits in that step
        rig.Step();
        rig.Received(Looted, kind: ReceivedFrom.Inventory, mod: "kiln-auto-loot", step: step);   // its event first
        rig.Note();
        rig.MoveResult(sent: sent);                                // then its answer
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Fact]
    public void A_piece_the_player_took_and_put_back_with_the_chest_still_open_never_comes_in_again()
    {
        var rig = new Rig();
        rig.Loot(Chest, K(Looted));
        rig.Reads.Put(Landed, Sword, Looted);                      // taken out by hand
        rig.Step();
        rig.Received(Looted, kind: ReceivedFrom.Inventory);        // Kiln's event: it arrived
        rig.Reads.Take(Looted);                                    // put back before the next look, and left there
        rig.SettleAll();
        rig.Reads.Put(Landed, Sword, Looted);                      // taken again from the same screen
        rig.Notice();
        rig.SettleAll();
        Assert.Empty(rig.Marked);
    }

    // ---------------------------------------------------------------- chest gear: marked, never salvaged by a rule

    [Fact]
    public void Gear_Auto_Loot_moves_out_of_a_chest_or_corpse_is_only_marked_when_the_rule_salvages()
    {
        var rig = new Rig(future: true);                           // also with automatic salvage on
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult();
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
        Assert.Equal([K(Looted)], rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains("rule marks #9") && l.Contains("never salvaged by a rule"));
    }

    [Fact]
    public void Gear_taken_out_of_world_loot_by_hand_is_only_marked_when_the_rule_salvages()
    {
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Loot(Chest, K(Looted));                                // the player's E, Auto Loot's loot-all, a chest's screen
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted, kind: ReceivedFrom.Inventory, source: Chest);
        rig.Notice();
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_piece_named_out_of_a_chest_and_as_a_ground_pickup_is_only_marked(bool eventFirst)
    {
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        if (eventFirst) rig.Received(Looted);
        rig.MoveResult();
        if (!eventFirst) rig.Received(Looted);
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Fact]
    public void Own_gear_in_world_loot_over_a_restart_is_never_salvaged()
    {
        // the sword was put into a world chest and the server restarted before anything could be saved: the new session
        // knows nothing of it, so it may be marked as loot, never salvaged
        var rig = new Rig(future: true);
        rig.Reads.Put(Other, Sword, Own);
        rig.Note();
        rig.Reads.Take(Own);
        rig.Reads.Containers[Chest] = [K(Own)];
        rig.Reads.Restart();
        var after = new Rig(rig.Reads, future: true);
        after.Settings.SalvageRuleAction = SalvageAction.Salvage;
        var sent = after.Send();
        after.Step();
        after.Reads.Put(Landed, Sword, Own, stamp: 101);           // Auto Loot moves it out
        after.MoveResult(Own, stamp: 101, sent: sent);
        after.SettleAll();
        Assert.Empty(after.Salvaged);
        var again = new Rig(after.Reads, future: true);                          // and once more, by hand, after another restart
        again.Settings.SalvageRuleAction = SalvageAction.Salvage;
        again.Reads.Take(Own);
        again.Loot(Chest, K(Own, 101));
        again.Reads.Put(Landed, Sword, Own, stamp: 101);
        again.Notice();
        again.SettleAll();
        Assert.Empty(again.Salvaged);
    }

    [Fact]
    public void Gear_a_player_joins_with_never_reaches_salvage()
    {
        // B joins carrying a sword (a character's inventory loads with no event) and puts it into world loot before the
        // first note sees it; A takes it out by hand or Auto Loot moves it to A
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Reads.Put(Other, Sword, Own, who: Second);
        rig.Reads.Take(Own, who: Second);
        rig.Loot(Chest, K(Own));
        rig.Reads.Put(Landed, Sword, Own);
        rig.Step();
        rig.Received(Own, kind: ReceivedFrom.Inventory, source: Chest);
        rig.Notice();
        rig.MoveResult(Own);
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
    }

    [Fact]
    public void Gear_another_player_took_and_returned_while_a_move_was_out_is_never_salvaged()
    {
        // A's move is sent and waits; B takes the sword (Kiln's event) and puts it back; then A's move commits
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        var sent = rig.Send();
        rig.Step();
        rig.Reads.Put(Other, Sword, Looted, who: Second);
        rig.Received(Looted, kind: ReceivedFrom.Inventory, who: Second, source: Chest);
        rig.Reads.Take(Looted, who: Second);
        rig.Step();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult(sent: sent);
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
    }

    // ---------------------------------------------------------------- ground loot only while nothing else happens to it

    /// <summary>A sword picked up loose from the ground: ground loot a rule may salvage.</summary>
    private static Rig PickedUp(SalvageAction action = SalvageAction.Salvage)
    {
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = action;
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted);
        Assert.True(rig.MaySalvage());
        return rig;
    }

    [Fact]
    public void A_ground_pickup_put_into_a_chest_and_taken_back_by_hand_is_only_marked()
    {
        var rig = PickedUp();
        rig.Reads.Take(Looted);                                    // into the player's own chest at once
        rig.Step();
        rig.Reads.Put(Other, Sword, Looted);                       // and out again by hand, before any note
        rig.Received(Looted, kind: ReceivedFrom.Inventory, source: Chest);
        Assert.False(rig.MaySalvage());
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Fact]
    public void A_ground_pickup_Auto_Loot_moves_back_out_of_a_chest_is_only_marked()
    {
        var rig = PickedUp();
        rig.Reads.Take(Looted);                                    // into a chest
        rig.Step();
        var sent = rig.Send();                                     // Auto Loot's move out of it, sent after the pickup
        rig.Step();
        rig.Reads.Put(Other, Sword, Looted);
        rig.MoveResult(sent: sent, slot: Other);                   // carried before: the move itself is left
        Assert.False(rig.MaySalvage());
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Fact]
    public void A_ground_pickup_seen_in_world_loot_is_no_ground_loot_any_more()
    {
        var rig = PickedUp();
        rig.Reads.Take(Looted);
        rig.Loot(Chest, K(Looted));                                // put into world loot, and that loot opened
        Assert.False(rig.MaySalvage());
    }

    [Fact]
    public void A_ground_pickup_a_note_misses_in_its_player_s_inventories_is_no_ground_loot_any_more()
    {
        var rig = PickedUp();
        rig.Reads.Take(Looted);                                    // into the player's own chest
        rig.Step(500);
        rig.Note();
        Assert.False(rig.MaySalvage());
        rig.Reads.Put(Landed, Sword, Looted);                      // back, with nothing said about it
        rig.Step(500);
        rig.Note();
        Assert.False(rig.MaySalvage());                            // for good
    }

    [Fact]
    public void A_ground_pickup_seen_in_another_player_s_hands_is_no_ground_loot_any_more()
    {
        var rig = PickedUp();
        rig.Reads.Take(Looted);
        rig.Reads.Put(Other, Sword, Looted, who: Second);          // B has it now (no event names it)
        rig.Step(500);
        rig.Note(Second);
        Assert.False(rig.MaySalvage());
        Assert.False(rig.MaySalvage(who: Second));
    }

    [Fact]
    public void A_ground_pickup_another_player_receives_is_no_ground_loot_for_anyone()
    {
        var rig = PickedUp();
        rig.Reads.Take(Looted);
        rig.Reads.Put(Other, Sword, Looted, who: Second);
        rig.Step();
        rig.Received(Looted, kind: ReceivedFrom.Inventory, who: Second, source: Chest);
        Assert.False(rig.MaySalvage());
        Assert.False(rig.MaySalvage(who: Second));
        rig.Reads.Take(Looted, who: Second);                       // and back to the player who picked it up
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted, kind: ReceivedFrom.Inventory, source: Chest);
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
    }

    [Fact]
    public void A_ground_pickup_of_a_player_who_left_is_no_ground_loot_any_more()
    {
        var rig = PickedUp();
        rig.Intake.Forget(Player);
        Assert.False(rig.MaySalvage());
    }

    [Fact]
    public void A_ground_pickup_ruled_for_salvage_is_asked_again_before_its_take()
    {
        // the rule queued its salvage; the player puts it into a chest and takes it back before the queue gets to it
        var rig = PickedUp();
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Salvaged);
        Assert.True(rig.MaySalvage());                             // what the queued salvage asks right before its take
        rig.Reads.Take(Looted);
        rig.Step();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Received(Looted, kind: ReceivedFrom.Inventory, source: Chest);
        Assert.False(rig.MaySalvage());                            // the queue skips it: it stays, marked
        Assert.Equal([K(Looted)], rig.Marked);
    }

    [Fact]
    public void A_late_pickup_event_for_a_piece_seen_out_of_a_chest_never_makes_it_ground_loot()
    {
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult();                                          // out of a chest
        rig.Step();
        rig.Received(Looted);                                      // a pickup event names it after all
        Assert.False(rig.MaySalvage());
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
    }

    // ---------------------------------------------------------------- loose items mods spawned

    [Fact]
    public void A_pickup_of_a_loose_item_a_mod_spawned_is_only_marked()
    {
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Spawns.Add(Loose);                                     // a mod dropped it (from gear it took off a player, say)
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted);                                      // the game's own pickup: World, no mod
        Assert.False(rig.MaySalvage());
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
        Assert.Equal([K(Looted)], rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains("came from a loose item a mod spawned"));
    }

    [Fact]
    public void A_pickup_whose_loose_item_nothing_names_the_maker_of_is_only_marked()
    {
        // automatic salvage on, but Kiln does not say who made the loose item (no origin on its event, a loader outside
        // Kiln, Kiln's EMF adapter spawning with NO_TRACK): fail closed
        var rig = new Rig(future: true);
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted, origin: LooseSource.Unknown);
        Assert.False(rig.MaySalvage());
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
        Assert.Equal([K(Looted)], rig.Marked);
    }

    // ---------------------------------------------------------------- Kiln's checked take

    [Fact]
    public void Without_a_checked_take_a_rule_that_salvages_only_marks_ground_loot()
    {
        var rig = PickedUp();
        rig.Atomic = false;                                        // an older Kiln, or Kiln says it does not run here
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
        Assert.Equal([K(Looted)], rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains("rule marks #9") && l.Contains("no checked take"));
    }

    [Fact]
    public void A_rule_salvages_ground_loot_only_with_a_checked_take()
    {
        var rules = SalvageRules.Parse("weapons:rare");
        var item = new SalvageItem(Player, Landed, new EntityId(Looted), Sword, 5, 2, SalvageBlock.None, 10, "#9", 1);
        Assert.Equal(RuleStep.Salvage, SalvageRuling.Decide(SalvageReady.Ready, item, rules, SalvageKind.Weapons, SalvageAction.Salvage, SalvageOrigin.Ground, true));
        Assert.Equal(RuleStep.Mark, SalvageRuling.Decide(SalvageReady.Ready, item, rules, SalvageKind.Weapons, SalvageAction.Salvage, SalvageOrigin.Ground, false));
    }

    // ---------------------------------------------------------------- 0.2.21 as shipped: every rule only marks

    [Fact]
    public void Automatic_salvage_is_off_in_this_release()
    {
        Assert.False(AutoSalvage.On);
        Assert.Contains("automatic salvage is off", SalvageAutoRules.Off(AutoSalvage.On, checkedTakes: true));
        Assert.StartsWith("salvage rules: mark only", SalvageAutoRules.Line(AutoSalvage.On));
    }

    [Theory]
    [InlineData(LooseSource.Game)]      // even should Kiln name the game as the loose item's maker
    [InlineData(LooseSource.Unknown)]   // as every pickup reads in 0.2.21
    public void A_rule_that_salvages_never_salvages_ground_loot_it_only_marks(LooseSource origin)
    {
        var rig = new Rig();
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;   // a 0.2.20 setting, or one in the file
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Step();
        rig.Received(Looted, origin: origin);
        rig.SettleAll();
        Assert.Empty(rig.Salvaged);
        Assert.Equal([K(Looted)], rig.Marked);
        Assert.Contains(rig.Log, l => l.Contains("rule marks #9") && l.Contains("automatic salvage is off"));
    }

    [Fact]
    public void A_rule_that_salvages_only_marks_with_automatic_salvage_off()
    {
        var rules = SalvageRules.Parse("weapons:rare");
        var item = new SalvageItem(Player, Landed, new EntityId(Looted), Sword, 5, 2, SalvageBlock.None, 10, "#9", 1);
        var auto = SalvageAutoRules.Off(AutoSalvage.On, checkedTakes: true) is null;
        Assert.Equal(RuleStep.Mark, SalvageRuling.Decide(SalvageReady.Ready, item, rules, SalvageKind.Weapons, SalvageAction.Salvage, SalvageOrigin.Ground, auto));
    }
}
