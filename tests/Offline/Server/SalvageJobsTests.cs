// SPDX-License-Identifier: MIT
// The salvage flow against a fake world: no runes without the take, no take without room, owed runes when the give
// fails, and the ledger empty after a clean salvage.
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

internal sealed class FakeSalvageWorld : ISalvageWorld
{
    public long NowMs { get; set; }
    public readonly Dictionary<EntityId, SalvageItem> Bag = new();
    public readonly Dictionary<EntityId, string?> Tickets = new();
    public int Runes;
    public bool Room = true, TakeWorks = true, GiveWorks = true, TicketWorks = true, GiveThrows;
    public ulong Steam = 1000;
    public int Saves;
    public readonly List<string> Lines = [];
    public uint RuneItem { get; set; } = 77;

    public EntityId ReadThrowsFor = EntityId.None;
    /// <summary>Only the player's own items, as KilnSalvageWorld reads only their own inventories.</summary>
    public SalvageItem? Read(EntityId player, EntityId itemEntity) =>
        itemEntity == ReadThrowsFor ? throw new InvalidOperationException("read")
        : Bag.TryGetValue(itemEntity, out var i) && i.Holder == player ? i : null;
    public ulong SteamIdOf(EntityId player) => Steam == 0 ? 0 : Steam + player.Value;
    public bool SetTicket(EntityId itemEntity, string? ticket)
    {
        if (!TicketWorks) return false;
        Tickets[itemEntity] = ticket;
        return true;
    }
    public Action? DuringFits, OnGive;   // run while the fit check is out, and when runes are given
    public int FitsAsked;
    public int? RoomFor;   // set: only this many runes fit (each check on its own)
    public void FitsGive(EntityId holder, uint item, int count, Action<bool> fits)
    {
        FitsAsked++;
        DuringFits?.Invoke();
        fits(Room && (RoomFor is not { } most || count <= most));
    }
    public bool HoldTakes;          // Kiln runs a take in the next step: the answer waits for TakeAnswers
    private Action? _heldTake;
    /// <summary>Kiln's checked take runs here (Items.CheckedTakesAvailable): it reads the gem slot inside the take and
    /// takes nothing with a gem in it (GemSocketed). Without it a rule's take is refused (Unavailable) and a player's runs
    /// Kiln's plain take, which does not look at the gem slot.</summary>
    public bool CheckedTakes = true;
    public readonly List<EntityId> GemsLost = [];   // what a plain take took with a gem in it
    public readonly List<string> Refusals = [];     // the statuses of takes that took nothing
    public readonly List<bool> TakesAsked = [];     // checkedOnly of each take asked
    public void Take(SalvageItem item, bool checkedOnly, Action<bool> done)
    {
        TakesAsked.Add(checkedOnly);
        void Run()
        {
            var gem = Bag.TryGetValue(item.ItemEntity, out var now) && now.Block == SalvageBlock.Gem;
            string? refused = !CheckedTakes && checkedOnly ? "Unavailable" : CheckedTakes && gem ? "GemSocketed" : !TakeWorks ? "Refused" : null;
            if (refused is not null)
            {
                Refusals.Add(refused);
                done(false);
                return;
            }
            if (gem) GemsLost.Add(item.ItemEntity);
            done(Bag.Remove(item.ItemEntity));
        }
        if (HoldTakes) _heldTake = Run;
        else Run();
    }
    public void TakeAnswers()
    {
        var take = _heldTake;
        _heldTake = null;
        take?.Invoke();
    }
    public void Give(EntityId holder, uint item, int count, Action<bool> done)
    {
        if (GiveThrows) throw new InvalidOperationException("boom");
        if (GiveWorks) Runes += count;
        OnGive?.Invoke();
        done(GiveWorks);
    }
    public void SaveLedger(SalvageLedger ledger) => Saves++;
    public void Log(string line) => Lines.Add(line);

    /// <summary>A gem goes into the item (a player at a forge, another mod by code): nothing holds it.</summary>
    public void Socket(EntityId item) => Bag[item] = Bag[item] with { Block = SalvageBlock.Gem };

    /// <summary>These items as the player's window names them: each one particular item (entity and the stamp it has
    /// now; one not here: stamp 0).</summary>
    public ItemKey[] Keys(params EntityId[] items) =>
        items.Select(e => Bag.TryGetValue(e, out var i) ? i.Key : new ItemKey(e, 0)).ToArray();

    public EntityId Add(uint entity, int runes, SalvageBlock block = SalvageBlock.None)
    {
        var e = new EntityId(entity);
        Bag[e] = new SalvageItem(new EntityId(1), entity, e, 5, 10, 1, block, runes, "Sword " + entity);
        return e;
    }
}

public sealed class SalvageJobsTests
{
    private static readonly EntityId Player = new(1);

    /// <param name="auto">Automatic salvage on (a later release): a rule's request may take. Off: as 0.2.21 ships.</param>
    private static (FakeSalvageWorld W, SalvageJobs J, List<SalvageOutcome> Out) Rig(bool auto = false)
    {
        var w = new FakeSalvageWorld();
        return (w, new SalvageJobs(w, new SalvageLedger(), autoSalvage: auto || AutoSalvage.On), []);
    }

    [Fact]
    public void Marked_gear_becomes_its_runes_and_the_ledger_ends_empty()
    {
        var (w, j, outs) = Rig();
        var a = w.Add(10, 9);
        var b = w.Add(11, 20);
        j.Enqueue(Player, w.Keys(a, b), outs.Add);
        Assert.Equal(new SalvageOutcome(2, 29, 0, SalvageBlock.None), Assert.Single(outs));
        Assert.Empty(w.Bag);
        Assert.Equal(29, w.Runes);
        Assert.Empty(j.Ledger.Entries);
        Assert.Equal(2, w.Lines.Count(l => l.StartsWith("salvage: player")));
    }

    [Fact]
    public void Blocked_and_vanished_items_are_skipped_untouched()
    {
        var (w, j, outs) = Rig();
        var worn = w.Add(10, 9, SalvageBlock.Equipped);
        j.Enqueue(Player, w.Keys(worn, new EntityId(99)), outs.Add);
        Assert.Equal(new SalvageOutcome(0, 0, 2, SalvageBlock.Equipped), outs[0]);
        Assert.True(w.Bag.ContainsKey(worn));
        Assert.Equal(0, w.Runes);
    }

    [Fact]
    public void No_room_for_the_runes_takes_nothing()
    {
        var (w, j, outs) = Rig();
        w.Room = false;
        var a = w.Add(10, 9);
        var b = w.Add(11, 9);
        j.Enqueue(Player, w.Keys(a, b), outs.Add);
        Assert.Equal(new SalvageOutcome(0, 0, 2, SalvageBlock.NoRoom), outs[0]);
        Assert.Equal(2, w.Bag.Count);
        Assert.Empty(j.Ledger.Entries);
    }

    [Fact]
    public void An_item_whose_runes_have_no_room_is_skipped_and_the_next_one_still_salvaged()
    {
        var (w, j, outs) = Rig();
        w.RoomFor = 10;                 // room for 10 runes: the 20-rune item does not fit, the 9-rune ones do
        var a = w.Add(10, 9);
        var big = w.Add(11, 20);
        var c = w.Add(12, 9);
        j.Enqueue(Player, w.Keys(a, big, c), outs.Add);
        Assert.Equal(new SalvageOutcome(2, 18, 1, SalvageBlock.NoRoom), Assert.Single(outs));
        Assert.Equal([big], w.Bag.Keys);  // only the one without room stays
        Assert.Equal(18, w.Runes);
        Assert.Equal(3, w.FitsAsked);
        Assert.Empty(j.Ledger.Entries);
    }

    [Fact]
    public void A_take_that_fails_gives_no_runes_and_leaves_no_ticket()
    {
        var (w, j, outs) = Rig();
        w.TakeWorks = false;
        var a = w.Add(10, 9);
        j.Enqueue(Player, w.Keys(a), outs.Add);
        Assert.Equal(0, w.Runes);
        Assert.Empty(j.Ledger.Entries);
        Assert.Null(w.Tickets[a]);
        Assert.Equal(SalvageBlock.Changed, outs[0].Reason);
    }

    [Fact]
    public void Without_a_ticket_nothing_is_taken()
    {
        var (w, j, outs) = Rig();
        w.TicketWorks = false;
        var a = w.Add(10, 9);
        j.Enqueue(Player, w.Keys(a), outs.Add);
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Empty(j.Ledger.Entries);
    }

    [Fact]
    public void Runes_that_do_not_fit_after_the_take_are_owed_and_paid_later()
    {
        var (w, j, outs) = Rig();
        w.GiveWorks = false;
        var a = w.Add(10, 9);
        j.Enqueue(Player, w.Keys(a), outs.Add);
        Assert.Empty(w.Bag);
        Assert.Equal(9, j.OwedRunes(Player));
        Assert.Equal(LedgerState.Owed, Assert.Single(j.Ledger.Entries).State);
        Assert.Contains(w.Lines, l => l.Contains("owed"));
        w.GiveWorks = true;
        j.PayOwed(Player);
        Assert.Equal(9, w.Runes);
        Assert.Empty(j.Ledger.Entries);
    }

    [Fact]
    public void Each_state_change_is_saved_into_the_ledger()
    {
        var (w, j, _) = Rig();
        j.Enqueue(Player, w.Keys(w.Add(10, 9)), null);
        Assert.Equal(3, w.Saves);   // taking, owed, paid
    }

    [Fact]
    public void A_step_that_throws_skips_the_item_and_the_queue_goes_on_with_the_runes_owed()
    {
        var (w, j, outs) = Rig();
        w.GiveThrows = true;
        j.Enqueue(Player, w.Keys(w.Add(10, 9), w.Add(11, 5)), outs.Add);
        Assert.Single(outs);                                   // the request ended
        Assert.Empty(w.Bag);                                   // both taken
        Assert.Equal(14, j.OwedRunes(Player));                 // and both owed, paid by PayOwed
        w.GiveThrows = false;
        j.PayOwed(Player);
        Assert.Equal(14, w.Runes);
    }

    [Fact]
    public void A_read_that_throws_for_the_next_item_skips_only_that_one()
    {
        var (w, j, outs) = Rig();
        var a = w.Add(10, 9);
        var bad = w.Add(11, 5);
        var c = w.Add(12, 7);
        w.ReadThrowsFor = bad;
        j.Enqueue(Player, w.Keys(a, bad, c), outs.Add);
        Assert.Equal(new SalvageOutcome(2, 16, 1, SalvageBlock.Changed), Assert.Single(outs));
        Assert.True(w.Bag.ContainsKey(bad));
        Assert.Empty(j.Ledger.Entries);
    }

    [Fact]
    public void A_player_whose_account_is_not_known_salvages_nothing()
    {
        var (w, j, outs) = Rig();
        w.Steam = 0;
        var a = w.Add(10, 9);
        j.Enqueue(Player, w.Keys(a), outs.Add);
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Empty(j.Ledger.Entries);
        // said as what it is, not as "moved or changed" (0.2.0 told a hosting player that)
        Assert.Equal(SalvageBlock.NoAccount, outs[0].Reason);
    }

    [Fact]
    public void An_item_named_twice_is_salvaged_once()
    {
        var (w, j, outs) = Rig();
        var a = w.Add(10, 9);
        j.Enqueue(Player, w.Keys(a, a), outs.Add);
        Assert.Equal(9, w.Runes);
        Assert.Equal(1, outs[0].Salvaged);
    }

    // ---------------------------------------------------------------- 0.2.21 review: salvage that stops takes nothing

    [Fact]
    public void Salvage_stopping_while_the_fit_check_runs_takes_nothing()
    {
        var w = new FakeSalvageWorld();
        var ready = true;
        var gone = new List<ItemKey>();
        var j = new SalvageJobs(w, new SalvageLedger(), () => ready, item => gone.Add(item.Key));
        var outs = new List<SalvageOutcome>();
        var a = w.Add(10, 9);
        var b = w.Add(11, 9);
        w.DuringFits = () => ready = false;                        // the server switches salvage off meanwhile
        j.Enqueue(Player, w.Keys(a, b), outs.Add);
        Assert.Equal(2, w.Bag.Count);                              // nothing taken
        Assert.Equal(0, w.Runes);
        Assert.Empty(j.Ledger.Entries);                            // no entry, no ticket
        Assert.False(w.Tickets.ContainsKey(a));
        Assert.Empty(gone);
        Assert.Equal(new SalvageOutcome(0, 0, 2, SalvageBlock.Stopped), Assert.Single(outs));
        Assert.Contains(w.Lines, l => l.Contains("stopped before its take"));
    }

    [Fact]
    public void Salvage_stopping_between_queued_items_starts_no_more()
    {
        var w = new FakeSalvageWorld();
        var ready = true;
        var gone = new List<ItemKey>();
        var j = new SalvageJobs(w, new SalvageLedger(), () => ready, item => gone.Add(item.Key));
        var outs = new List<SalvageOutcome>();
        var a = w.Add(10, 9);
        var b = w.Add(11, 9);
        w.OnGive = () => ready = false;                            // the first item's runes come in, then it stops
        j.Enqueue(Player, w.Keys(a, b), outs.Add);
        Assert.False(w.Bag.ContainsKey(a));
        Assert.True(w.Bag.ContainsKey(b));
        Assert.Equal(1, w.FitsAsked);                              // the second one never started
        Assert.Equal([new ItemKey(a, 0)], gone);                   // the taken item's history ends
        Assert.Equal(new SalvageOutcome(1, 9, 1, SalvageBlock.Stopped), Assert.Single(outs));
    }

    [Fact]
    public void A_request_queued_after_salvage_stopped_takes_nothing_and_owed_runes_are_still_paid()
    {
        var w = new FakeSalvageWorld();
        var ledger = new SalvageLedger();
        var j = new SalvageJobs(w, ledger, () => false);
        var outs = new List<SalvageOutcome>();
        var t = ledger.Begin(w.SteamIdOf(Player), "Old sword", w.RuneItem, 4, 0);
        ledger.Taken(t);                                           // runes owed from before
        var a = w.Add(10, 9);
        j.Enqueue(Player, w.Keys(a), outs.Add);
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Equal(SalvageBlock.Stopped, outs[0].Reason);
        j.PayOwed(Player);
        Assert.Equal(4, w.Runes);
    }

    [Fact]
    public void An_item_kept_while_its_runes_are_checked_is_not_taken()
    {
        var (w, j, outs) = Rig();
        var a = w.Add(10, 9);
        w.DuringFits = () => w.Bag[a] = w.Bag[a] with { Block = SalvageBlock.Kept };   // the player hits Keep meanwhile
        j.Enqueue(Player, w.Keys(a), outs.Add);
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Equal(0, w.Runes);
        Assert.Empty(j.Ledger.Entries);
        Assert.False(w.Tickets.ContainsKey(a));
        Assert.Equal(new SalvageOutcome(0, 0, 1, SalvageBlock.Kept), Assert.Single(outs));
        Assert.Contains(w.Lines, l => l.Contains("changed while its runes were checked (Kept)"));
    }

    [Theory]
    [InlineData("gem")]
    [InlineData("worn")]
    [InlineData("moved")]
    [InlineData("other item")]
    [InlineData("levelled")]
    public void An_item_that_changes_while_its_runes_are_checked_is_not_taken(string change)
    {
        var (w, j, outs) = Rig();
        var a = w.Add(10, 9);
        w.DuringFits = () => w.Bag[a] = change switch
        {
            "gem" => w.Bag[a] with { Block = SalvageBlock.Gem },
            "worn" => w.Bag[a] with { Block = SalvageBlock.Equipped },
            "moved" => w.Bag[a] with { Slot = 99 },
            "other item" => w.Bag[a] with { Stamp = 2 },             // the id now names another item
            _ => w.Bag[a] with { Runes = 30 },
        };
        j.Enqueue(Player, w.Keys(a), outs.Add);
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Equal(0, w.Runes);
        Assert.Empty(j.Ledger.Entries);
        Assert.Equal(1, outs[0].Skipped);
    }

    [Fact]
    public void A_rule_s_request_takes_only_the_very_item_it_named()
    {
        var (w, j, outs) = Rig(auto: true);
        var a = w.Add(10, 9);
        w.Bag[a] = w.Bag[a] with { Stamp = 2 };                   // the ruled sword (stamp 1) is gone; id 10 is another item
        j.EnqueueRule(Player, [new ItemKey(a, 1)], outs.Add);
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Equal(SalvageBlock.Changed, outs[0].Reason);
        w.Bag[a] = w.Bag[a] with { Stamp = 1 };
        j.EnqueueRule(Player, [new ItemKey(a, 1)], outs.Add);
        Assert.False(w.Bag.ContainsKey(a));
    }

    // ---------------------------------------------------------------- the take is out: Keep waits for its answer

    private static SalvageRow Row(EntityId item) => new(item.Value, 9, 5, 1, SalvageRowFlags.Marked, SalvageBlock.None, 9);

    [Fact]
    public void Keep_on_an_item_whose_take_is_out_is_refused_and_the_window_says_so()
    {
        var (w, j, outs) = Rig();
        var a = w.Add(10, 9);
        var b = w.Add(11, 20);
        w.HoldTakes = true;
        j.Enqueue(Player, w.Keys(a, b), outs.Add);
        Assert.True(j.Taking(a));                                  // checked a last time; Kiln takes it in the next step
        Assert.False(j.Taking(b));
        var lines = new List<string>();
        Assert.Equal([b], SalvageServer.Changeable(j, Player, [a, b], lines.Add));   // the player hits Keep on both
        Assert.Contains(lines, l => l.Contains($"changed {a} while being salvaged; refused"));
        var rows = SalvageServer.Showing([Row(a), Row(b)], j);
        Assert.Equal([SalvageBlock.Salvaging, SalvageBlock.None], rows.Select(r => r.Block));
        w.Bag[b] = w.Bag[b] with { Block = SalvageBlock.Kept };   // b's Keep goes through
        w.TakeAnswers();                                           // a is taken: it never showed as kept
        Assert.False(j.Taking(a));
        Assert.False(w.Bag.ContainsKey(a));
        Assert.True(w.Bag.ContainsKey(b));
        Assert.Equal(new SalvageOutcome(1, 9, 1, SalvageBlock.Kept), Assert.Single(outs));
        Assert.Equal([a, b], SalvageServer.Changeable(j, Player, [a, b], lines.Add));
    }

    [Fact]
    public void An_item_whose_take_was_refused_can_be_kept_once_it_answered()
    {
        var (w, j, outs) = Rig();
        var a = w.Add(10, 9);
        w.HoldTakes = true;
        w.TakeWorks = false;
        j.Enqueue(Player, w.Keys(a), outs.Add);
        Assert.Empty(SalvageServer.Changeable(j, Player, [a], _ => { }));
        w.TakeAnswers();
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Equal([a], SalvageServer.Changeable(j, Player, [a], _ => { }));
        Assert.Equal(SalvageBlock.None, SalvageServer.Showing([Row(a)], j)[0].Block);
    }

    // ---------------------------------------------------------------- 0.2.21 review: the take itself refuses a gem

    [Fact]
    public void A_gem_socketed_while_the_take_is_out_keeps_the_item_with_its_gem()
    {
        var (w, j, outs) = Rig();
        var a = w.Add(10, 9);
        w.HoldTakes = true;
        j.Enqueue(Player, w.Keys(a), outs.Add);                          // checked a last time; Kiln takes it in the next step
        w.Socket(a);                                               // a gem goes in meanwhile: nothing holds the forge
        w.TakeAnswers();                                           // Kiln's checked take reads the gem slot inside the take
        Assert.Empty(w.GemsLost);
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Equal(["GemSocketed"], w.Refusals);
        Assert.Equal(0, w.Runes);
        Assert.Empty(j.Ledger.Entries);
        Assert.Null(w.Tickets[a]);
        Assert.Equal(new SalvageOutcome(0, 0, 1, SalvageBlock.Changed), Assert.Single(outs));
    }

    [Fact]
    public void A_rule_s_salvage_without_a_checked_take_takes_nothing()
    {
        // an older Kiln, or Kiln says checked takes do not run here: a rule's item stays (its rule marked it already)
        var (w, j, outs) = Rig(auto: true);
        w.CheckedTakes = false;
        var a = w.Add(10, 9);
        j.EnqueueRule(Player, [new ItemKey(a, 0)], outs.Add);
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Equal(["Unavailable"], w.Refusals);
        Assert.Equal([true], w.TakesAsked);                        // asked as checked only
        Assert.Equal(0, w.Runes);
        Assert.Empty(j.Ledger.Entries);
    }

    [Fact]
    public void A_salvage_the_player_asks_for_takes_as_before_without_a_checked_take()
    {
        var (w, j, outs) = Rig();
        w.CheckedTakes = false;
        var a = w.Add(10, 9);
        j.Enqueue(Player, w.Keys(a), outs.Add);
        Assert.False(w.Bag.ContainsKey(a));
        Assert.Equal([false], w.TakesAsked);
        Assert.Equal(9, w.Runes);
    }

    // ---------------------------------------------------------------- 0.2.21 review: a rule's item must still be ground loot

    [Fact]
    public void A_rule_s_item_that_is_no_longer_ground_loot_when_it_starts_is_not_taken()
    {
        var (w, j, outs) = Rig(auto: true);
        var a = w.Add(10, 9);
        j.EnqueueRule(Player, [new ItemKey(a, 0)], outs.Add, _ => false);   // it went through a chest since the rule ruled
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Equal(0, w.FitsAsked);
        Assert.Empty(w.TakesAsked);
        Assert.Equal(new SalvageOutcome(0, 0, 1, SalvageBlock.Changed), Assert.Single(outs));
        Assert.Contains(w.Lines, l => l.Contains("no longer ground loot a rule may salvage"));
    }

    [Fact]
    public void A_rule_s_item_that_stops_being_ground_loot_while_its_runes_are_checked_is_not_taken()
    {
        var (w, j, outs) = Rig(auto: true);
        var a = w.Add(10, 9);
        var ground = true;
        w.DuringFits = () => ground = false;                       // a chest round trip while the fit check is out
        j.EnqueueRule(Player, [new ItemKey(a, 0)], outs.Add, _ => ground);
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Equal(1, w.FitsAsked);
        Assert.Empty(w.TakesAsked);
        Assert.Empty(j.Ledger.Entries);
        Assert.Equal(new SalvageOutcome(0, 0, 1, SalvageBlock.Changed), Assert.Single(outs));
    }

    [Fact]
    public void A_rule_s_item_still_ground_loot_is_taken_by_a_checked_take()
    {
        var (w, j, outs) = Rig(auto: true);
        var a = w.Add(10, 9);
        var asked = new List<ItemKey>();
        j.EnqueueRule(Player, [new ItemKey(a, 0)], outs.Add, k => { asked.Add(k); return true; });
        Assert.False(w.Bag.ContainsKey(a));
        Assert.Equal([true], w.TakesAsked);
        Assert.Equal([new ItemKey(a, 0), new ItemKey(a, 0)], asked);   // as it starts and right before its take
        Assert.Equal(9, w.Runes);
    }

    // ---------------------------------------------------------------- 0.2.21 as shipped: no rule destroys gear

    [Fact]
    public void A_rule_s_request_never_reaches_a_take_while_automatic_salvage_is_off()
    {
        var (w, j, outs) = Rig();                                  // as 0.2.21 ships
        var a = w.Add(10, 9);
        var b = w.Add(11, 5);
        j.EnqueueRule(Player, [new ItemKey(a, 0), new ItemKey(b, 0)], outs.Add, _ => true);
        Assert.Equal(2, w.Bag.Count);
        Assert.Equal(0, w.FitsAsked);
        Assert.Empty(w.TakesAsked);
        Assert.Empty(j.Ledger.Entries);
        Assert.Equal(new SalvageOutcome(0, 0, 2, SalvageBlock.Stopped), Assert.Single(outs));
        Assert.Contains(w.Lines, l => l.Contains("automatic salvage is off"));
        j.Enqueue(Player, w.Keys(a), outs.Add);                          // the player's own salvage still runs
        Assert.False(w.Bag.ContainsKey(a));
        Assert.Equal([false], w.TakesAsked);
    }

    // ---------------------------------------------------------------- 0.2.21 review: the player's salvage takes the very item they saw

    [Fact]
    public void A_player_s_salvage_never_takes_an_item_that_got_the_id_while_an_earlier_take_waits()
    {
        var (w, j, outs) = Rig();
        var a = w.Add(10, 9);
        var b = w.Add(11, 5);
        w.Bag[a] = w.Bag[a] with { Stamp = 7 };
        w.Bag[b] = w.Bag[b] with { Stamp = 8 };
        var tokens = new SalvageTokens();
        var sent = w.Keys(a, b).Select(tokens.Of).ToArray();     // the window's rows
        w.HoldTakes = true;
        j.Enqueue(Player, SalvageServer.Exact(tokens, Player, sent, _ => { }, out _), outs.Add);
        Assert.True(j.Taking(a));                                  // a's take is out
        w.Bag[b] = w.Bag[b] with { Stamp = 9, Name = "Newcomer" }; // b is gone meanwhile and a new item got its id
        w.TakeAnswers();
        Assert.False(w.Bag.ContainsKey(a));
        Assert.True(w.Bag.ContainsKey(b));                         // the newcomer is never taken
        Assert.Equal([false], w.TakesAsked);
        Assert.Equal(9, w.Runes);
        Assert.Equal(new SalvageOutcome(1, 9, 1, SalvageBlock.Changed), Assert.Single(outs));
    }

    [Fact]
    public void A_window_token_reads_back_to_the_very_item_it_was_given_for()
    {
        var tokens = new SalvageTokens();
        var sword = new ItemKey(new EntityId(10), 7);
        var t = tokens.Of(sword);
        Assert.Equal(10u, (uint)t);                                // marks and Keep still go by the entity
        Assert.NotEqual(0ul, t >> 32);
        Assert.Equal(t, tokens.Of(sword));                         // the same row keeps its token
        Assert.Equal(sword, tokens.Item(t));
        var newcomer = new ItemKey(new EntityId(10), 9);           // another item on the same id
        Assert.NotEqual(t, tokens.Of(newcomer));
        Assert.Equal(sword, tokens.Item(t));                       // the old token still names the old item only
        Assert.Equal(10ul, tokens.Of(new ItemKey(new EntityId(10), 0)));   // no stamp: a bare id, never salvaged
        tokens.Clear();
        Assert.Null(tokens.Item(t));
    }

    [Fact]
    public void A_bare_forged_or_stale_id_salvages_nothing()
    {
        var (w, j, outs) = Rig();
        var a = w.Add(10, 9);
        w.Bag[a] = w.Bag[a] with { Stamp = 7 };
        var tokens = new SalvageTokens();
        var real = tokens.Of(w.Bag[a].Key);
        var lines = new List<string>();
        ulong[] sent = [a.Value, (5ul << 32) | a.Value, real ^ (1ul << 40), 0];   // 0.2.20's bare id, forged, stale, none
        var exact = SalvageServer.Exact(tokens, Player, sent, lines.Add, out var refused);
        Assert.Empty(exact);
        Assert.Equal(4, refused);
        Assert.Contains(lines, l => l.Contains("by an id this server did not give"));
        j.Enqueue(Player, exact, outs.Add);
        Assert.True(w.Bag.ContainsKey(a));
        Assert.Empty(w.TakesAsked);
        Assert.Equal(0, w.FitsAsked);
        Assert.Equal([w.Bag[a].Key], SalvageServer.Exact(tokens, Player, [real, real], _ => { }, out refused));
        Assert.Equal(0, refused);
    }

    [Fact]
    public void Salvage_takes_nothing_the_sender_does_not_hold()
    {
        var (w, j, outs) = Rig();
        var mine = w.Add(10, 9);
        var theirs = w.Add(11, 9);
        var chest = w.Add(12, 9);
        w.Bag[theirs] = w.Bag[theirs] with { Holder = new EntityId(2), Stamp = 11 };    // another player's backpack
        w.Bag[chest] = w.Bag[chest] with { Holder = new EntityId(500), Stamp = 12 };    // a world container
        var tokens = new SalvageTokens();
        // the other player's own window gave tokens for their item and the chest's; this player sends them, and an id
        // that was never anyone's
        var sent = new[] { tokens.Of(w.Bag[theirs].Key), tokens.Of(w.Bag[chest].Key), tokens.Of(new ItemKey(new EntityId(99), 3)) };
        j.Enqueue(Player, SalvageServer.Exact(tokens, Player, sent, _ => { }, out _), outs.Add);
        Assert.Equal(3, w.Bag.Count);
        Assert.Empty(w.TakesAsked);
        Assert.Equal(0, w.FitsAsked);
        Assert.Empty(j.Ledger.Entries);
        Assert.Equal(new SalvageOutcome(0, 0, 3, SalvageBlock.Changed), Assert.Single(outs));
        j.Enqueue(Player, w.Keys(mine), outs.Add);                 // their own still goes
        Assert.False(w.Bag.ContainsKey(mine));
    }

    [Fact]
    public void Kiln_s_salvage_world_reads_only_the_sender_s_own_inventory()
    {
        using var kiln = new KilnHarness();
        var sword = kiln.Items.AddItem("Sword", 1, gear: true);
        EntityId Holding(out EntityId gear)
        {
            var holder = kiln.Entities.Create();
            var inv = kiln.Items.AddContainer(holder);
            inv.Put(sword);
            gear = inv.Slots.First(s => !s.IsEmpty).ItemEntity;
            return holder;
        }
        var me = Holding(out var mine);
        Holding(out var theirs);                                   // another player's
        Holding(out var chests);                                   // a world container's
        var world = kiln.Run(() => new KilnSalvageWorld(new Data(), new FakeClock(), null, _ => { }));
        Assert.Equal(mine, kiln.Run(() => world.Read(me, mine))?.ItemEntity);
        Assert.Null(kiln.Run(() => world.Read(me, theirs)));
        Assert.Null(kiln.Run(() => world.Read(me, chests)));
        Assert.Null(kiln.Run(() => world.Read(me, new EntityId(0x7FFF_FF00))));   // an id no one has
    }
}
