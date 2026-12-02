// SPDX-License-Identifier: MIT
// 0.2.21: a move like a pickup brings chest gear two ways, in its ledger (SalvageServer.MovedIn) and with the game's
// pickup notice (SalvageServer.Arrived), and Loot Leveler may swap the piece for a copy in the slot it landed in before,
// between or after the two reads. The salvage rules take the piece, or its copy, once.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class SalvageIntakeTests
{
    private static readonly EntityId Player = new(1);
    private const uint Sword = 9, NextSword = 19, Ring = 10;   // NextSword: Loot Leveler's next tier of the same kind
    private const ulong Landed = 0x3_0000_0500;               // the backpack slot the sword lands in
    private const uint Looted = 500, Copy = 501;               // the looted sword's item entity, and its copy's

    private sealed class FakeReads : ISalvageReads
    {
        public readonly Dictionary<ulong, SalvageItem> Slots = new();   // the player's gear by slot

        public void Put(ulong slot, uint item, uint entity, int rarity = 2) =>
            Slots[slot] = new SalvageItem(Player, slot, new EntityId(entity), item, 5, rarity, SalvageBlock.None, 10, "#" + item);

        public SalvageItem? Read(EntityId player, EntityId itemEntity) =>
            Slots.Values.Where(s => s.ItemEntity == itemEntity).Select(s => (SalvageItem?)s).FirstOrDefault();

        public SalvageItem? AtSlot(EntityId player, ulong slot) => Slots.TryGetValue(slot, out var s) ? s : null;
        public IReadOnlyList<EntityId> CarriedEntities(EntityId player) => Slots.Values.Select(s => s.ItemEntity).ToList();
        public SalvageKind KindOf(uint item) => item == Ring ? SalvageKind.Rings : SalvageKind.Weapons;
        public bool IsGear(uint item) => true;
    }

    /// <summary>SalvageServer's glue around the intake: the pickup notice (Arrived), the move's ledger (MovedIn), and
    /// the settle every 250 ms with ApplyRules' once per item.</summary>
    private sealed class Rig
    {
        public readonly FakeClock Clock = new() { NowMs = 1_000_000 };
        public readonly FakeReads Reads = new();
        public readonly List<string> Log = [];
        public readonly List<(uint Item, string How)> Ruled = [];
        public readonly SalvageIntake Intake;

        public Rig() => Intake = new SalvageIntake(Reads, new SalvageSettle(Clock), Log.Add);

        public void Notice(uint item = Sword, ulong slot = Landed)
        {
            if (Intake.Landed(Player, item, slot) is { } x) Intake.Fresh(Player, x, "pickup");
        }

        public void MoveAnswer(uint entity = Looted, uint item = Sword, ulong slot = Landed) =>
            Intake.Moved(Player, new MovedGear(new EntityId(entity), item, slot), "auto loot");

        public void Step(long ms = 16) => Clock.NowMs += ms;

        public void SettleFor(long ms)
        {
            for (long t = 0; t < ms; t += 250)
            {
                Clock.NowMs += 250;
                foreach (var (_, item, how) in Intake.Settled())
                    if (Intake.Rule(item.ItemEntity)) Ruled.Add((item.ItemEntity.Value, how));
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
        Assert.Single(rig.Ruled);
        Assert.Equal(Copy, rig.Ruled[0].Item);
        // the looted sword, gone, finds no other copy: no second "replaced" line for the piece the rules already took
        Assert.DoesNotContain(rig.Log, l => l.Contains("new world gear was replaced"));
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
