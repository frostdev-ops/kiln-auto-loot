// SPDX-License-Identifier: MIT
// 0.2.27 (Pawz): blast mining's pure part. What a blast removed per terrain material, how many items that is at the
// game's cells per item (the rest kept for the next blast), whose dig a terraform is (the spawn table), and the dig
// the game makes run again with the same player for the game's permission check. The numbers in the carry test are
// the lab's (dev32-autoloot-blast, 2026-12-04): a bomb on a stone cube removed 503.6 cells, an arrow then 259.4.
using Kiln;
using KilnAutoLoot.Core;
using Xunit;

namespace KilnAutoLoot.Offline;

public sealed class BlastRulesTests
{
    private const byte Dirt = 1, Stone = 2, Wall = 157;

    // ---------------------------------------------------------------- what a dig removed

    [Fact]
    public void Removed_counts_emptied_and_thinned_cells_per_terrain_material()
    {
        Voxel[] before = [Voxel.Of(Dirt), Voxel.Of(Dirt), Voxel.Of(Stone), Voxel.Of(Stone, 200), Voxel.Of(Wall), Voxel.Air];
        Voxel[] after = [Voxel.Air, Voxel.Of(Dirt, 0), Voxel.Of(Stone, 55), Voxel.Of(Stone, 200), Voxel.Air, Voxel.Air];
        var lost = BlastRules.Removed(before, after);
        Assert.Equal(2, lost.Count);
        Assert.Equal(510, lost[Dirt]);    // one cell's material went (all its fill), one kept the material at fill 0
        Assert.Equal(200, lost[Stone]);   // thinned from 255 to 55; the untouched one adds nothing
        Assert.False(lost.ContainsKey(Wall));   // a building block (128..255) is no ground material
    }

    [Fact]
    public void Removed_ignores_cells_that_gained_and_a_shorter_read()
    {
        Voxel[] before = [Voxel.Of(Dirt, 100), Voxel.Of(Dirt)];
        Voxel[] after = [Voxel.Of(Dirt, 180)];
        Assert.Empty(BlastRules.Removed(before, after));
        Assert.Empty(BlastRules.Removed([], []));
    }

    [Fact]
    public void Credit_is_cropped_to_the_actual_volume_inside_the_template_snapshot()
    {
        var snapshot = new CellBox(-2, -2, -2, 2, 2, 2);
        var credit = new CellBox(-1, -2, -2, 1, 2, 2);
        var before = Enumerable.Repeat(Voxel.Of(Dirt), 8).ToArray();
        var after = Enumerable.Repeat(Voxel.Air, 8).ToArray();
        Assert.Equal(4 * 255, BlastRules.RemovedIn(before, after, snapshot, credit)[Dirt]);
        Assert.Empty(BlastRules.RemovedIn(before, after, snapshot, new CellBox(0,0,0,2,2,2)));
        Assert.Empty(BlastRules.RemovedIn(before[..4], after, snapshot, credit));
    }

    // ---------------------------------------------------------------- items at the game's rate

    [Fact]
    public void Items_divide_by_the_games_cells_per_item_and_carry_the_rest()
    {
        long carry = 0;
        Assert.Equal(261, BlastRules.Items(ref carry, 522 * 255, 2));   // dirt: 2 cells per item
        Assert.Equal(0, carry);
        carry = 0;
        Assert.Equal(100, BlastRules.Items(ref carry, 128406, 5));      // stone: 503.6 cells, 5 per item
        Assert.Equal(128406 - 100 * 5 * 255, carry);                     // 3.6 cells wait for the next blast
        Assert.Equal(52, BlastRules.Items(ref carry, 66153, 5));         // 259.4 + 3.6 = 263 cells
        Assert.Equal(128406 + 66153 - 152 * 5 * 255, carry);
    }

    [Fact]
    public void Items_give_nothing_for_no_rate_or_no_matter()
    {
        long carry = 77;
        Assert.Equal(0, BlastRules.Items(ref carry, 1000, 0));
        Assert.Equal(0, BlastRules.Items(ref carry, 0, 2));
        Assert.Equal(0, BlastRules.Items(ref carry, -5, 2));
        Assert.Equal(77, carry);
        Assert.Equal(0, BlastRules.Items(ref carry, 100, 2));   // 177 of 510: not an item yet
        Assert.Equal(177, carry);
    }

    [Fact]
    public void Overlap_needs_a_shared_cell()
    {
        var a = new CellBox(0, 0, 0, 4, 4, 4);
        Assert.True(BlastRules.Overlap(a, new CellBox(3, 3, 3, 4, 4, 4)));
        Assert.False(BlastRules.Overlap(a, new CellBox(4, 0, 0, 4, 4, 4)));   // touching faces
        Assert.False(BlastRules.Overlap(a, new CellBox(0, -4, 0, 4, 4, 4)));
        Assert.True(BlastRules.Overlap(a, a));
    }

    // ---------------------------------------------------------------- which digs, whose

    [Fact]
    public void Refusal_takes_only_a_removal_with_a_sane_radius_damage_and_point()
    {
        var hit = new BlastDamage(3000, 2500, 2000, 1500, 25);
        var at = new WorldPosition(3833, 888.5, 1153.8);
        Assert.Null(BlastRules.Refusal(BlastRules.Remove, 2.5f, hit, at));
        Assert.NotNull(BlastRules.Refusal(1, 2.5f, hit, at));                    // an add
        Assert.NotNull(BlastRules.Refusal(BlastRules.Remove, float.NaN, hit, at));
        Assert.NotNull(BlastRules.Refusal(BlastRules.Remove, 0f, hit, at));
        Assert.NotNull(BlastRules.Refusal(BlastRules.Remove, BlastRules.MaxRange + 1, hit, at));
        Assert.NotNull(BlastRules.Refusal(BlastRules.Remove, 2.5f, default, at));
        Assert.NotNull(BlastRules.Refusal(BlastRules.Remove, 2.5f, hit, new WorldPosition(double.NaN, 0, 0)));
    }

    [Fact]
    public void Mines_needs_the_players_switch_and_the_servers()
    {
        Assert.True(BlastRules.Mines(new PersonalSettings { BlastMining = true }, new ServerLimits()));
        Assert.False(BlastRules.Mines(new PersonalSettings(), new ServerLimits()));   // off by default
        Assert.False(BlastRules.Mines(new PersonalSettings { BlastMining = true }, new ServerLimits { AllowBlastMining = false }));
        Assert.True(new ServerLimits().AllowBlastMining);
    }

    [Fact]
    public void Fixed_point_positions_round_trip()
    {
        long x = 3833L * 4294967296 + 1431655765, y = 888L * 4294967296 + (1L << 31), z = -1153L * 4294967296;
        var p = BlastRules.PositionOf(x, y, z);
        Assert.Equal(888.5, p.Y);
        Assert.Equal(x, BlastRules.FixedOf(p.X));
        Assert.Equal(y, BlastRules.FixedOf(p.Y));
        Assert.Equal(z, BlastRules.FixedOf(p.Z));
        var bytes = new byte[24];
        BitConverter.GetBytes(x).CopyTo(bytes, 0);
        BitConverter.GetBytes(y).CopyTo(bytes, 8);
        BitConverter.GetBytes(z).CopyTo(bytes, 16);
        Assert.Equal(p, BlastRules.PositionOf(bytes));
        Assert.Equal(default, BlastRules.PositionOf(new byte[23]));
    }

    [Fact]
    public void Damage_reads_the_games_five_values()
    {
        var b = new byte[BlastDamage.Size];
        int[] v = [3000, 2500, 2000, 1500, 25];
        for (var i = 0; i < 5; i++) BitConverter.GetBytes(v[i]).CopyTo(b, i * 4);
        Assert.Equal(new BlastDamage(3000, 2500, 2000, 1500, 25), BlastDamage.Read(b));
        Assert.Equal("3000/2500/2000/1500/25", BlastDamage.Read(b).ToString());
        Assert.Equal(default, BlastDamage.Read(new byte[19]));
        Assert.False(default(BlastDamage).Any);
    }

    [Fact]
    public void A_bombs_dig_runs_again_with_the_player_as_its_permission_check()
    {
        var h = BlastRules.Hierarchy(16);   // lab: the game's terraform read 00000000 <self> 00000000 10000000
        Assert.Equal(16, h.Length);
        Assert.Equal(16u, BitConverter.ToUInt32(h, 12));
        Assert.All(h[..12], b => Assert.Equal(0, b));   // no parent, no weapon; the engine makes the entity its own root
        Assert.Equal(7, BlastRules.PlayerFaction);
    }

    // ---------------------------------------------------------------- the spawn table

    private const long M = 1L << 32;   // one metre in fixed point

    [Fact]
    public void Spawns_match_within_a_sixteenth_of_a_metre_once()
    {
        var t = new BlastSpawns();
        Assert.False(t.Any);
        t.Add(10 * M, 20 * M, 30 * M, 16, 0x1ddb5ab5, 1000);
        Assert.True(t.Any);
        Assert.Equal((0u, 0u), t.Take(10 * M + M / 8, 20 * M, 30 * M, 1000));   // 1/8 m off
        Assert.Equal((16u, 0x1ddb5ab5u), t.Take(10 * M + M / 32, 20 * M - M / 32, 30 * M, 1100));
        Assert.Equal((0u, 0u), t.Take(10 * M, 20 * M, 30 * M, 1100));   // taken once
        Assert.False(t.Any);
    }

    [Fact]
    public void Coincident_blasts_do_not_take_another_players_spawn()
    {
        var table = new BlastSpawns();
        table.Add(0, 0, 0, 16, 1, 1000);
        table.Add(0, 0, 0, 17, 2, 1001);
        Assert.Equal((17u, 2u), table.Take(0, 0, 0, 1002, 17));
        Assert.Equal((0u, 0u), table.Take(0, 0, 0, 1002, 18));
        Assert.Equal((16u, 1u), table.Take(0, 0, 0, 1002, 16));
    }

    [Fact]
    public void Spawns_age_out_and_the_oldest_match_goes_first()
    {
        var t = new BlastSpawns();
        t.Add(0, 0, 0, 16, 1, 1000);
        Assert.Equal((0u, 0u), t.Take(0, 0, 0, 1000 + BlastRules.SpawnMaxAgeMs + 1));
        Assert.Equal((0u, 0u), t.Take(0, 0, 0, 999));   // a clock that went back
        t.Add(0, 0, 0, 17, 2, 2000);
        t.Add(0, 0, 0, 18, 3, 2100);
        Assert.Equal((16u, 1u), t.Take(0, 0, 0, 2200));
        Assert.Equal((17u, 2u), t.Take(0, 0, 0, 2200));
        Assert.Equal((18u, 3u), t.Take(0, 0, 0, 2200));
    }

    [Fact]
    public void A_full_spawn_table_drops_its_oldest_and_clear_forgets_all()
    {
        var t = new BlastSpawns(2);
        t.Add(1 * M, 0, 0, 16, 1, 0);
        t.Add(2 * M, 0, 0, 17, 2, 0);
        t.Add(3 * M, 0, 0, 18, 3, 0);   // takes the first slot
        Assert.Equal(0u, t.Take(1 * M, 0, 0, 10).Player);
        Assert.Equal(18u, t.Take(3 * M, 0, 0, 10).Player);
        t.Add(4 * M, 0, 0, 0, 4, 0);    // no player: not noted
        Assert.Equal(0u, t.Take(4 * M, 0, 0, 10).Player);
        t.Clear();
        Assert.False(t.Any);
        Assert.Equal(0u, t.Take(2 * M, 0, 0, 10).Player);
    }
}
