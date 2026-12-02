// SPDX-License-Identifier: MIT
// 0.2.21: a move like a pickup brings chest gear two ways, in its ledger (SalvageServer.MovedIn) and with the game's
// pickup notice (SalvageServer.Arrived), and Loot Leveler may swap the piece for a copy in the slot it landed in before,
// between or after the two reads. The salvage rules take the piece, or its copy, once.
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
    private const ulong Other = 0x3_0000_0600, Third = 0x3_0000_0700;   // other backpack slots
    private const uint Looted = 500, Copy = 501;               // the looted sword's item entity, and its copy's
    private const uint Own = 900;                              // a sword the player had before the move

    private sealed class FakeReads : ISalvageReads
    {
        public readonly Dictionary<ulong, SalvageItem> Slots = new();   // the player's gear by slot

        public void Put(ulong slot, uint item, uint entity, int rarity = 2, ulong stamp = 1) =>
            Slots[slot] = new SalvageItem(Player, slot, new EntityId(entity), item, 5, rarity, SalvageBlock.None, 10, "#" + item, stamp);

        public void Take(uint entity)
        {
            foreach (var (slot, s) in Slots.ToList())
                if (s.ItemEntity.Value == entity) Slots.Remove(slot);
        }

        public SalvageItem? Read(EntityId player, EntityId itemEntity) =>
            Slots.Values.Where(s => s.ItemEntity == itemEntity).Select(s => (SalvageItem?)s).FirstOrDefault();

        public SalvageItem? AtSlot(EntityId player, ulong slot) => Slots.TryGetValue(slot, out var s) ? s : null;
        public IReadOnlyList<EntityId> CarriedEntities(EntityId player) => Slots.Values.Select(s => s.ItemEntity).ToList();
        public SalvageKind KindOf(uint item) => item == Ring ? SalvageKind.Rings : SalvageKind.Weapons;
        public bool IsGear(uint item) => true;
    }

    /// <summary>SalvageServer's glue around the intake: the pickup notice (Arrived), the move's ledger (MovedIn, with what
    /// the player carried when the loop sent it), and the settle every 250 ms with ApplyRules' once per item.</summary>
    private sealed class Rig
    {
        public readonly FakeClock Clock = new() { NowMs = 1_000_000 };
        public readonly FakeReads Reads = new();
        public readonly List<string> Log = [];
        public readonly List<(uint Item, string How)> Ruled = [];
        public readonly List<ItemKey> RuledKeys = [];
        public readonly SalvageSettle Settle;
        public readonly SalvageIntake Intake;
        public HashSet<ItemKey> Before = [];   // what the player carried when the loop sent the move

        public Rig()
        {
            Settle = new SalvageSettle(Clock);
            Intake = new SalvageIntake(Reads, Settle, Log.Add);
        }

        /// <summary>Gear the player has before the move: their own.</summary>
        public void Had(ulong slot, uint item, uint entity, int rarity = 2)
        {
            Reads.Put(slot, item, entity, rarity);
            Before.Add(Reads.Slots[slot].Key);
        }

        public void Notice(uint item = Sword, ulong slot = Landed)
        {
            if (Intake.Landed(Player, item, slot) is { } x) Intake.Fresh(Player, x, "pickup");
        }

        public void MoveAnswer(uint entity = Looted, uint item = Sword, ulong slot = Landed, int rarity = 2, ulong stamp = 1)
        {
            var gear = new MovedGear(new EntityId(entity), item, slot, stamp);
            Intake.Moved(new GearMove(Player, Chest, true, rarity, Before, [gear]), gear, "auto loot");
        }

        public void Step(long ms = 16) => Clock.NowMs += ms;

        public void SettleFor(long ms)
        {
            for (long t = 0; t < ms; t += 250)
            {
                Clock.NowMs += 250;
                foreach (var (_, item, how) in Intake.Settled())
                    if (Intake.Rule(item.Key))
                    {
                        Ruled.Add((item.ItemEntity.Value, how));
                        RuledKeys.Add(item.Key);
                    }
            }
        }

        public void SettleAll() => SettleFor(SalvageSettle.WindowMs + 1000);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Gear_that_comes_both_ways_goes_to_the_rules_once(bool noticeFirst)
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        if (noticeFirst) rig.Notice();
        rig.Step();
        rig.MoveAnswer();
        rig.Step();
        if (!noticeFirst) rig.Notice();
        rig.SettleAll();
        Assert.Equal([(Looted, noticeFirst ? "pickup" : "auto loot")], rig.Ruled);
    }

    [Fact]
    public void A_plain_move_on_an_older_Kiln_still_brings_its_gear_alone()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveAnswer();
        rig.SettleAll();
        Assert.Equal([(Looted, "auto loot")], rig.Ruled);
    }

    [Fact]
    public void A_copy_swapped_in_before_either_read_counts_once()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, NextSword, Copy);   // Loot Leveler swapped the sword in the same step
        rig.Notice();
        rig.Step();
        rig.MoveAnswer();                          // the ledger's sword is gone: its landing slot is read again
        rig.SettleAll();
        Assert.Equal([(Copy, "pickup")], rig.Ruled);
        Assert.Single(rig.Log, l => l.Contains("another mod replaced it"));
    }

    [Fact]
    public void A_copy_swapped_in_after_the_pickup_notice_is_found_by_the_settle_once()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Notice();
        rig.Step();
        rig.Reads.Put(Landed, NextSword, Copy);   // Loot Leveler swaps it now
        rig.Step();
        rig.MoveAnswer();                          // gone, but the notice brought it: the settle finds the copy
        rig.SettleAll();
        Assert.Equal([(Copy, "pickup, replaced")], rig.Ruled);
    }

    [Fact]
    public void A_copy_swapped_in_after_the_move_answer_counts_once_and_says_so_once()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveAnswer();
        rig.Step();
        rig.Reads.Put(Landed, NextSword, Copy);   // Loot Leveler swaps it now
        rig.Step();
        rig.Notice();                              // the notice reads the copy in the landing slot
        rig.SettleAll();
        // the looted sword and its copy are one arrival: no second "replaced" line for the piece the rules already took
        Assert.Equal([(Copy, "auto loot, replaced")], rig.Ruled);
        Assert.DoesNotContain(rig.Log, l => l.Contains("new world gear was replaced"));
    }

    [Fact]
    public void Once_the_copy_is_processed_nothing_is_left_waiting_for_the_looted_sword()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveAnswer();                          // the ledger first
        rig.Step();
        rig.Reads.Take(Looted);
        rig.Reads.Put(Landed, NextSword, Copy);   // Loot Leveler swaps it
        rig.Step();
        rig.Notice();                              // the notice reads the copy: the looted sword's, not a second arrival
        rig.SettleFor(SalvageSettle.SettleMs + 250);
        Assert.Equal([(Copy, "auto loot, replaced")], rig.Ruled);
        rig.Reads.Take(Copy);                      // the rules salvaged the copy
        Assert.False(rig.Settle.Pending(Player));  // the looted sword is retired with it
        rig.Step(500);
        rig.Reads.Put(Other, Sword, 777);          // a plain sword of the same kind and rarity, with no notice
        rig.SettleAll();
        Assert.Equal([(Copy, "auto loot, replaced")], rig.Ruled);   // not "auto loot, replaced" a second time
    }

    [Fact]
    public void The_player_s_own_gear_in_the_landing_slot_is_never_taken_for_a_copy()
    {
        var rig = new Rig();
        rig.Had(Other, Sword, Own);                // the player's own sword, the same kind and rarity
        rig.Reads.Put(Landed, Sword, Looted);      // the move lands
        rig.Reads.Take(Looted);                    // the looted sword leaves the bag (not thrown away: no toss)
        rig.Reads.Take(Own);
        rig.Reads.Put(Landed, Sword, Own);         // and the player's own sword sits in its slot now
        rig.MoveAnswer();
        rig.SettleAll();
        Assert.Empty(rig.Ruled);
        Assert.DoesNotContain(rig.Log, l => l.Contains("another mod replaced it"));
    }

    [Fact]
    public void Without_what_the_player_had_before_the_move_no_copy_is_guessed()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, NextSword, Copy);   // gone already; what is there could be anyone's
        rig.Intake.Moved(new GearMove(Player, Chest, true, 2, null, [new MovedGear(new EntityId(Looted), Sword, Landed, 1)]),
            new MovedGear(new EntityId(Looted), Sword, Landed, 1), "auto loot");
        rig.SettleAll();
        Assert.Empty(rig.Ruled);
    }

    [Fact]
    public void A_looted_sword_thrown_away_has_no_copy()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Settle.Tossed(new EntityId(Looted));   // the player threw it away at once
        rig.Reads.Take(Looted);
        rig.Reads.Put(Landed, Sword, 777);         // gear of the same kind lands in its slot later
        rig.MoveAnswer();
        rig.SettleAll();
        Assert.Empty(rig.Ruled);
    }

    [Fact]
    public void A_looted_sword_the_rules_had_already_has_no_copy()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Notice();
        rig.SettleAll();                           // the rules took it (and salvaged it)
        rig.Reads.Take(Looted);
        rig.Reads.Put(Landed, Sword, 777);         // a sword that came with no notice now sits in that slot
        rig.MoveAnswer();                          // the ledger, late
        rig.SettleAll();
        Assert.Equal([(Looted, "pickup")], rig.Ruled);
    }

    [Fact]
    public void A_copy_of_another_rarity_is_not_this_gear()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, NextSword, Copy, rarity: 3);   // gone, and an epic sword is there: not the rare one looted
        rig.MoveAnswer(rarity: 2);
        rig.SettleAll();
        Assert.Empty(rig.Ruled);
    }

    [Fact]
    public void A_copy_found_by_the_ledger_alone_counts_once()
    {
        var rig = new Rig();
        rig.Had(Other, Sword, Own);
        rig.Reads.Put(Landed, NextSword, Copy);   // swapped before the answer; no notice reached the rules
        rig.MoveAnswer();
        rig.SettleAll();
        Assert.Equal([(Copy, "auto loot, replaced")], rig.Ruled);
        Assert.Single(rig.Log, l => l.Contains("another mod replaced it"));
    }

    [Fact]
    public void A_new_item_that_gets_a_ruled_item_s_entity_id_meets_the_rules()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted, stamp: 1);
        rig.MoveAnswer(stamp: 1);
        rig.SettleAll();
        rig.Reads.Take(Looted);                    // salvaged: the game frees the id
        rig.Reads.Put(Other, Sword, Looted, stamp: 2);   // and hands it to the next sword the player loots
        rig.Notice(Sword, Other);
        rig.SettleAll();
        Assert.Equal([new ItemKey(new EntityId(Looted), 1), new ItemKey(new EntityId(Looted), 2)], rig.RuledKeys);
        rig.Notice(Sword, Other);                  // the same item again: once
        rig.SettleAll();
        Assert.Equal(2, rig.RuledKeys.Count);
    }

    [Fact]
    public void Gear_the_rules_had_is_never_the_replacement_of_another()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.Notice();                              // the looted sword
        rig.Step();
        rig.Reads.Put(Other, Sword, 600);
        rig.Notice(Sword, Other);                  // a second sword, of the same kind and rarity
        rig.Step(100);
        rig.Reads.Take(Looted);                    // Loot Leveler takes the first; its copy comes a moment later
        rig.SettleFor(SalvageSettle.SettleMs + 500);   // the second settles and the rules take it
        Assert.Equal([(600u, "pickup")], rig.Ruled);
        rig.Reads.Put(Landed, NextSword, Copy);
        rig.SettleAll();
        Assert.Equal([(600u, "pickup"), (Copy, "pickup, replaced")], rig.Ruled);
    }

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

    [Fact]
    public void A_late_notice_for_gear_the_rules_already_took_adds_nothing()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Sword, Looted);
        rig.MoveAnswer();
        rig.SettleAll();
        rig.Notice();
        rig.MoveAnswer();
        rig.SettleAll();
        Assert.Equal([(Looted, "auto loot")], rig.Ruled);
    }

    [Fact]
    public void Other_gear_in_the_landing_slot_is_not_this_pickup()
    {
        var rig = new Rig();
        rig.Reads.Put(Landed, Ring, 502);   // the sword went, a ring is there now
        rig.MoveAnswer();
        rig.Notice();
        rig.SettleAll();
        Assert.Empty(rig.Ruled);
    }
}
