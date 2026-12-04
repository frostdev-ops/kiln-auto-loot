// SPDX-License-Identifier: MIT
// The fake GAME destroys cells. IBlastWorld cannot dig: observation failures never control the vanilla action.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;

namespace KilnAutoLoot.Offline.BlastMiningTests;

public sealed class BlastMiningTests
{
    private const uint DirtItem = 1001, StoneItem = 1002;
    private static readonly EntityId Player = new(16);
    private static readonly Guid Template = new("1ddb5ab5-d732-4fe3-94dd-30ffbd51c14c");
    private static readonly BlastDamage Hit = new(3000, 2500, 2000, 1500, 25);
    private static BlastShot Shot(double x = 10) => new(Player, new(x, 0, 0), 2.5f, Hit, 1, false, Template);
    private static BlastDigCall Call(BlastShot shot, uint self = 100, bool rooted = false, uint player = 16) =>
        new(self, self, 1, 0, shot.At, shot.Range, shot.Damage, player, rooted);

    private sealed class FakeWorld : IBlastWorld
    {
        public readonly Dictionary<int, Voxel[]> Cells = [];
        public readonly List<(EntityId Player, uint Item, int Count)> Given = [];
        public readonly List<(uint Item, int Count, WorldPosition At)> Dropped = [];
        public int Reads, DigCells = 4, Room = int.MaxValue;
        public bool ReadThrows, Unreadable, DropFails, DelayGive, Gone, WrongTemplate;
        public BlastPlayerSession? Identity = new(16, 1);
        public Action<int>? FinishGive;
        public CellBox BoxAround(WorldPosition at, double half) => new((int)at.X, 0, 0, 2, 2, 2);
        public Voxel[]? Read(CellBox box)
        {
            Reads++;
            if (ReadThrows) throw new InvalidOperationException("injected observation failure");
            return Unreadable || !Cells.TryGetValue(box.X, out var c) ? null : [.. c];
        }
        public void VanillaDig(BlastShot shot)
        {
            var cells = Cells[(int)shot.At.X];
            for (var i = 0; i < DigCells; i++) cells[i] = Voxel.Air;
        }
        public string? MaterialsMissing() => null;
        public (uint Item, int CellsPerItem)? Yield(byte m) => m switch { 1 => (DirtItem, 2), 2 => (StoneItem, 5), _ => null };
        public void Give(EntityId p, uint item, int count, Action<int> given)
        {
            var got = Math.Min(count, Room); Room -= got; Given.Add((p, item, count));
            if (DelayGive) FinishGive = given; else given(got);
        }
        public bool Drop(uint item, int count, WorldPosition at)
        {
            if (DropFails) return false;
            Dropped.Add((item, count, at)); return true;
        }
        public BlastPlayerSession? Session(EntityId p) => Identity;
        public Guid? TemplateOf(EntityId e) => Gone ? null : WrongTemplate ? Guid.Empty : Template;
    }
    private static (BlastMining Mining, FakeWorld World) Rig(byte material = 1)
    {
        var w = new FakeWorld(); w.Cells[10] = Enumerable.Repeat(Voxel.Of(material), 8).ToArray();
        var m = new BlastMining(_ => { }, w); m.SetPlayers([16u]); return (m, w);
    }
    private static void Apply(BlastMining m, FakeWorld w, BlastShot s, uint self = 100)
    {
        m.BeforeDig(Call(s, self));
        w.VanillaDig(s);              // never conditional on the observer's admission or success
        m.AfterDig(Call(s, self));
    }
    private static void Finish(BlastMining m) { m.AfterStep(); m.Step(); }

    [Fact]
    public void Vanilla_digs_once_and_the_observer_gives_only_its_measured_removal()
    {
        var (m, w) = Rig(); var s = Shot();
        Assert.True(m.Offer(s)); m.Step(); Apply(m, w, s); Finish(m);
        Assert.Equal(4, w.Cells[10].Count(v => v.Fill == 0));
        Assert.Equal((Player, DirtItem, 2), Assert.Single(w.Given));
        Assert.Equal(1, m.Dug); Assert.Equal(2, m.Items);
        Assert.DoesNotContain(typeof(IBlastWorld).GetMethods(), f => f.Name == "Dig");
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Failed_before_or_after_read_cannot_lose_the_four_cell_vanilla_crater(bool before)
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s);
        w.ReadThrows = before; m.Step(); Apply(m, w, s);
        w.ReadThrows = !before; Finish(m);
        Assert.Equal(4, w.Cells[10].Count(v => v.Fill == 0)); Assert.Empty(w.Given);
    }

    [Fact]
    public void A_dig_before_its_snapshot_runs_normally_but_earns_no_bonus()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); Apply(m, w, s); Finish(m);
        Assert.Equal(4, w.Cells[10].Count(v => v.Fill == 0)); Assert.Empty(w.Given);
    }

    [Fact]
    public void A_full_observation_queue_does_not_cancel_vanilla()
    {
        var (m, w) = Rig();
        for (var i = 0; i < BlastMining.MaxPending; i++) Assert.True(m.Offer(Shot(i + 100)));
        Assert.False(m.Offer(Shot())); Apply(m, w, Shot());
        Assert.Equal(4, w.Cells[10].Count(v => v.Fill == 0)); Assert.Equal(1, m.Full);
    }

    [Fact]
    public void One_pre_reads_at_most_eight_new_volumes_and_running_ones_still_use_capacity()
    {
        var (m, w) = Rig();
        for (var i = 0; i < BlastMining.MaxPending; i++)
        {
            w.Cells[i + 100] = Enumerable.Repeat(Voxel.Of(1), 8).ToArray(); m.Offer(Shot(i + 100));
        }
        m.Step(); Assert.Equal(8, w.Reads); Assert.False(m.Offer(Shot()));
    }

    [Fact]
    public void Stop_between_snapshot_and_native_cannot_lose_vanilla()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); m.Stop(); Apply(m, w, s); Finish(m);
        Assert.Equal(4, w.Cells[10].Count(v => v.Fill == 0)); Assert.Empty(w.Given);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void An_overlapping_vanilla_dig_before_or_after_our_native_is_never_credited(bool before)
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step();
        var other = Call(s, 200, rooted: true, player: 17);
        if (before) { m.BeforeDig(other); m.AfterDig(other); }
        Apply(m, w, s);
        w.Cells[10][4] = w.Cells[10][5] = Voxel.Air;
        if (!before) { m.BeforeDig(other); m.AfterDig(other); }
        Finish(m);
        Assert.Empty(w.Given); Assert.Equal(0, m.Items); Assert.Equal(1, m.Conflicts);
    }

    [Fact]
    public void Unrelated_digs_away_from_the_volume_do_not_lose_credit()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s);
        var other = Call(Shot(1000), 200, true, 17); m.BeforeDig(other); m.AfterDig(other); Finish(m);
        Assert.Equal(2, Assert.Single(w.Given).Count);
    }

    [Fact]
    public void Two_coincident_player_blasts_under_credit_instead_of_double_counting()
    {
        var (m, w) = Rig(); var s = Shot(); m.SetPlayers([16u, 17u]);
        m.Offer(s); m.Offer(s with { Player = new(17) }); m.Step();
        Apply(m, w, s); m.BeforeDig(Call(s, 200, player: 17)); m.AfterDig(Call(s, 200, player: 17)); Finish(m);
        Assert.Empty(w.Given); Assert.Equal(2, m.Conflicts);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Exact_Kiln_edit_boxes_exclude_only_overlapping_windows(bool overlap)
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s);
        m.Edited(new CellBox(overlap ? 10 : 1000, 0, 0, 1, 1, 1)); Finish(m);
        Assert.Equal(overlap ? 0 : 2, m.Items);
    }

    [Fact]
    public void Add_or_flatten_calls_have_other_radius_arguments_and_must_not_use_the_remove_radius()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s);
        var flatten = Call(Shot(1000), 200, true, 17) with { Type = 2 };
        m.BeforeDig(flatten); m.AfterDig(flatten); Finish(m);
        Assert.Empty(w.Given); // unknown true footprint: conservative refusal, not the unrelated remove radius
    }

    [Fact]
    public void A_scaled_or_otherwise_unknown_foreign_footprint_cannot_be_assumed_far_away()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s);
        var scaled = Call(Shot(1000), 200, true, 17) with { FootprintKnown = false };
        m.BeforeDig(scaled); m.AfterDig(scaled); Finish(m); Assert.Empty(w.Given);
    }

    [Fact]
    public void Unbounded_or_lost_edit_coverage_never_assumes_the_window_was_quiet()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s);
        m.UnknownEdit(); Finish(m); Assert.Empty(w.Given); Assert.Equal(1, m.Conflicts);
    }

    [Fact]
    public void Edit_ledger_overflow_skips_credit_and_still_preserves_the_crater()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s);
        for (var i = 0; i <= BlastMining.MaxEdits; i++) m.Edited(new CellBox(1000, 0, 0, 1, 1, 1));
        Finish(m); Assert.Empty(w.Given); Assert.Equal(4, w.Cells[10].Count(v => v.Fill == 0));
    }

    [Fact]
    public void A_build_notice_after_the_Post_read_still_prevents_contaminated_credit()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s);
        w.Cells[10][4] = w.Cells[10][5] = Voxel.Air;
        m.AfterStep(); m.UnknownEdit(); m.Step(); Assert.Empty(w.Given);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Wrong_or_gone_original_entity_cannot_steal_an_observation(bool gone)
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s);
        w.Gone = gone; w.WrongTemplate = !gone; Finish(m); Assert.Empty(w.Given);
    }

    [Fact]
    public void An_already_run_foreign_native_may_no_longer_expose_its_actual_footprint()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s);
        // Another wrapper ran the native nearby, then restored or changed its argument variables before this observer.
        w.Cells[10][4] = w.Cells[10][5] = Voxel.Air;
        var changed = Call(Shot(1000), 200, true, 17) with { Decided = true };
        m.BeforeDig(changed); m.AfterDig(changed); Finish(m);
        Assert.Empty(w.Given);
    }

    [Fact]
    public void A_changed_footprint_counts_as_interference_instead_of_trusting_stale_arguments()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step();
        m.BeforeDig(Call(s)); w.VanillaDig(s); m.AfterDig(Call(s) with { Range = 1 }); Finish(m);
        Assert.Empty(w.Given);
    }

    [Fact]
    public void Duplicate_calls_cannot_pay_twice()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s);
        var other = Call(s) with { Site = 2 }; m.BeforeDig(other); m.AfterDig(other); Finish(m);
        Assert.Empty(w.Given);
    }

    [Fact]
    public void Fractions_carry_only_within_the_same_player_session()
    {
        var (m, w) = Rig(); var s = Shot(); w.DigCells = 3;
        for (var i = 0; i < 2; i++)
        {
            w.Cells[10] = Enumerable.Repeat(Voxel.Of(1), 8).ToArray(); m.Offer(s); m.Step(); Apply(m, w, s); Finish(m);
        }
        Assert.Equal(new[] { 1, 2 }, w.Given.Select(g => g.Count));
    }

    [Fact]
    public void A_reused_player_entity_gets_neither_an_old_credit_nor_its_fraction()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s);
        w.Identity = new(32, 100); Finish(m); Assert.Empty(w.Given);
    }

    [Fact]
    public void A_player_leaving_drops_observations_without_changing_the_dig()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); m.Left(Player); Apply(m, w, s); Finish(m);
        Assert.Empty(w.Given); Assert.Equal(4, w.Cells[10].Count(v => v.Fill == 0));
    }

    [Fact]
    public void Turning_the_switch_off_leaves_vanilla_and_gives_no_pending_bonus()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); m.SetPlayers([]); Apply(m, w, s); Finish(m);
        Assert.Empty(w.Given); Assert.Equal(4, w.Cells[10].Count(v => v.Fill == 0));
    }

    [Fact]
    public void Full_bag_overflow_drops_at_the_blast()
    {
        var (m, w) = Rig(); var s = Shot(); w.DigCells = 8; w.Room = 3;
        m.Offer(s); m.Step(); Apply(m, w, s); Finish(m);
        Assert.Equal((DirtItem, 1, s.At), Assert.Single(w.Dropped)); Assert.Equal(3, m.Items); Assert.Equal(0, m.Short);
    }

    [Fact]
    public void A_failed_drop_is_counted_short()
    {
        var (m, w) = Rig(); var s = Shot(); w.DigCells = 8; w.Room = 3; w.DropFails = true;
        m.Offer(s); m.Step(); Apply(m, w, s); Finish(m); Assert.Equal(1, m.Short);
    }

    [Fact]
    public void A_late_give_callback_never_drops_into_another_world()
    {
        var (m, w) = Rig(); var s = Shot(); w.DelayGive = true;
        m.Offer(s); m.Step(); Apply(m, w, s); Finish(m); Assert.NotNull(w.FinishGive);
        m.Stop(); w.FinishGive(0); Assert.Empty(w.Dropped);
    }

    [Fact]
    public void Missing_tiles_still_allow_the_game_to_destroy_terrain()
    {
        var (m, w) = Rig(); var s = Shot(); w.Unreadable = true;
        m.Offer(s); m.Step(); Apply(m, w, s); Finish(m);
        Assert.Empty(w.Given); Assert.Equal(4, w.Cells[10].Count(v => v.Fill == 0));
    }

    [Fact]
    public void Building_blocks_give_nothing()
    {
        var (m, w) = Rig(157); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s); Finish(m); Assert.Empty(w.Given);
    }

    [Fact]
    public void Finished_or_expired_observations_release_capacity()
    {
        var (m, w) = Rig(); var s = Shot(); m.Offer(s); m.Step(); Apply(m, w, s); Finish(m);
        for (var i = 0; i < BlastMining.MaxPending; i++) Assert.True(m.Offer(Shot(i + 100)));
        for (var i = 0; i <= BlastMining.MaxWaitSteps; i++) m.Step();
        Assert.True(m.Offer(s));
    }
}
