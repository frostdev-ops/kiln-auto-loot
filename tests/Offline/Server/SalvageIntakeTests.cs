// SPDX-License-Identifier: MIT
// 0.2.21: salvage destroys items, so the automatic rules take only gear the server can name exactly as world loot: a
// piece in the result of Auto Loot's own slot move, or a piece of world loot the player opened or looted, followed by
// entity and stamp into their inventories. Nothing is guessed from the slot a pickup landed in, and a piece another mod
// replaced as it landed (Loot Leveler's copy) is left to the player. The rules see each piece once, after it settled,
// and only while salvage still runs.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class SalvageIntakeTests
{
    private static readonly EntityId Player = new(1), Chest = new(77);
    private const uint Sword = 9, NextSword = 19, Ring = 10;   // NextSword: Loot Leveler's next tier of the same kind
    private const ulong Landed = 0x3_0000_0500;               // the backpack slot the sword lands in
    private const ulong Other = 0x3_0000_0600;                // another backpack slot
    private const uint Looted = 500, Copy = 501;               // the looted sword's item entity, and its copy's
    private const uint Own = 900;                              // a sword of the player's own
    private static ItemKey K(uint entity, ulong stamp = 1) => new(new EntityId(entity), stamp);

    private sealed class FakeReads : ISalvageReads
    {
        public readonly Dictionary<ulong, SalvageItem> Slots = new();             // the player's gear by slot
        public readonly Dictionary<EntityId, List<ItemKey>> Containers = new();   // world loot's gear

        public void Put(ulong slot, uint item, uint entity, ulong stamp = 1, int rarity = 2) =>
            Slots[slot] = new SalvageItem(Player, slot, new EntityId(entity), item, 5, rarity, SalvageBlock.None, 10, "#" + item, stamp);

        public void Take(uint entity)
        {
            foreach (var (slot, s) in Slots.ToList())
                if (s.ItemEntity.Value == entity) Slots.Remove(slot);
        }

        public SalvageItem? Read(EntityId player, EntityId itemEntity) =>
            Slots.Values.Where(s => s.ItemEntity == itemEntity).Select(s => (SalvageItem?)s).FirstOrDefault();

        public IReadOnlyCollection<ItemKey> CarriedKeys(EntityId player) => Slots.Values.Select(s => s.Key).ToHashSet();

        public IReadOnlyList<ItemKey> GearKeysIn(EntityId container) => Containers.GetValueOrDefault(container) ?? [];
    }

    /// <summary>SalvageServer's glue around the intake: Auto Loot's move results (MovedIn), world loot opened or looted
    /// (Follow), the pickup notice (Arrived: look now), and every 250 ms the hand watch (each 500 ms) and the rules on
    /// settled gear, which mark it here (a rule that takes all gear, action Mark, or Salvage).</summary>
    private sealed class Rig
    {
        public readonly FakeClock Clock = new() { NowMs = 1_000_000 };
        public readonly FakeReads Reads = new();
        public readonly List<string> Log = [];
        public readonly List<ItemKey> Marked = [], Salvaged = [];
        public readonly SalvageSettle Settle;
        public readonly SalvageIntake Intake;
        public readonly SalvageAutoRules Rules;
        public SalvageReady Ready = SalvageReady.Ready;
        public readonly PersonalSettings Settings = new() { SalvageRules = "all:legendary", SalvageRuleAction = SalvageAction.Mark };
        private long _nextLookMs;

        public Rig()
        {
            Settle = new SalvageSettle(Clock);
            Intake = new SalvageIntake(Reads, Settle, new SalvageHandTakes(Clock), Log.Add);
            Rules = new SalvageAutoRules(Intake, () => Ready, _ => Settings, i => i == Ring ? SalvageKind.Rings : SalvageKind.Weapons,
                (_, item) => Marked.Add(item.Key), (_, item) => Salvaged.Add(item.Key), Log.Add);
        }

        /// <summary>The result of Auto Loot's slot move names this piece.</summary>
        public void MoveResult(uint entity = Looted, ulong stamp = 1, uint item = Sword, ulong slot = Landed)
        {
            var gear = new MovedGear(new EntityId(entity), item, slot, stamp);
            Intake.Moved(new GearMove(Player, Chest, true, [gear]), gear, "auto loot");
        }

        /// <summary>A loot interaction with world loot, before the game moves anything.</summary>
        public void Loot(EntityId host, params ItemKey[] gear)
        {
            Reads.Containers[host] = [.. gear];
            Intake.Source(Player, host, "looted");
        }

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
        var rig = new Rig();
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
        var rig = new Rig();
        rig.Settings.SalvageRuleAction = SalvageAction.Salvage;
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveResult();
        rig.SettleAll();
        Assert.Equal([K(Looted)], rig.Salvaged);
        Assert.Empty(rig.Marked);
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
        Assert.Equal(RuleStep.Salvage, SalvageRuling.Decide(SalvageReady.Ready, item, rules, SalvageKind.Weapons, SalvageAction.Salvage));
        Assert.Equal(RuleStep.Mark, SalvageRuling.Decide(SalvageReady.Ready, item, rules, SalvageKind.Weapons, SalvageAction.Mark));
        Assert.Equal(RuleStep.NotReady, SalvageRuling.Decide(ready, item, rules, SalvageKind.Weapons, SalvageAction.Salvage));
        Assert.Equal(RuleStep.NotReady, SalvageRuling.Decide(ready, item, rules, SalvageKind.Weapons, SalvageAction.Mark));
    }

    [Fact]
    public void The_rules_steps_are_as_before_when_salvage_runs()
    {
        var rules = SalvageRules.Parse("weapons:rare");
        SalvageItem Item(int rarity, SalvageBlock block) => new(Player, Landed, new EntityId(Looted), Sword, 5, rarity, block, 10, "#9", 1);
        Assert.Equal(RuleStep.Blocked, SalvageRuling.Decide(SalvageReady.Ready, Item(2, SalvageBlock.Kept), rules, SalvageKind.Weapons, SalvageAction.Salvage));
        Assert.Equal(RuleStep.NoRule, SalvageRuling.Decide(SalvageReady.Ready, Item(3, SalvageBlock.None), rules, SalvageKind.Weapons, SalvageAction.Salvage));
        Assert.Equal(RuleStep.MarkOnBar, SalvageRuling.Decide(SalvageReady.Ready, Item(2, SalvageBlock.Elsewhere), rules, SalvageKind.Weapons, SalvageAction.Salvage));
    }
}
