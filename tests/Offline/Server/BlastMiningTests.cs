// SPDX-License-Identifier: MIT
// 0.2.27 (Pawz): blast mining's queue on the tick thread, with a world of its own instead of the game's. A taken blast
// is read, dug again (the game's same dig), and once that dig has run (or after the wait) read again: the player gets
// the removed ground's items at the game's cells per item, the rest kept for their next blast. Digs whose cells
// overlap wait for each other; a dig that cannot start, cells that cannot be read, a player who left and a full bag
// give what they can and say so in the counters.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.BlastMiningTests;

public sealed class BlastMiningTests
{
    private const uint DirtItem = 1001, StoneItem = 1002;
    private const byte Dirt = 1, Stone = 2, Wall = 157;
    private static readonly EntityId Player = new(16);
    private static readonly BlastDamage Hit = new(3000, 2500, 2000, 1500, 25);

    /// <summary>A world of one box per dig point: Dig empties <see cref="DigCells"/> cells of it, keyed by the dig's x.</summary>
    private sealed class FakeWorld : IBlastWorld
    {
        public readonly Dictionary<int, Voxel[]> Cells = [];
        public readonly List<BlastShot> Dug = [];
        public readonly List<(EntityId Player, uint Item, int Count)> Given = [];
        public readonly List<(uint Item, int Count, WorldPosition At)> Dropped = [];

        public bool DropFails, DelayGive;
        public Action<int>? FinishGive;
        public bool Drop(uint item, int count, WorldPosition at)
        {
            if (DropFails) return false;
            Dropped.Add((item, count, at));
            return true;
        }
        public string? DigFails;
        public bool Unreadable, Left;
        public int Room = int.MaxValue;   // how many items fit in the bag
        public int DigCells = 4;

        public CellBox BoxAround(WorldPosition at, double half) => new((int)at.X, 0, 0, 1, 1, 1);

        public Voxel[]? Read(CellBox box) => Unreadable ? null : Cells.TryGetValue(box.X, out var c) ? [.. c] : null;

        public string? Dig(BlastShot shot, out EntityId entity)
        {
            entity = new EntityId((uint)Dug.Count + 10000);
            if (DigFails is not null) return DigFails;
            Dug.Add(shot);
            var c = Cells[(int)shot.At.X];
            for (int i = 0, n = 0; i < c.Length && n < DigCells; i++)
                if (c[i].Fill > 0) { c[i] = Voxel.Air; n++; }
            return null;
        }

        public string? MaterialsMissing() => null;

        public (uint Item, int CellsPerItem)? Yield(byte material) => material switch
        {
            Dirt => (DirtItem, 2),
            Stone => (StoneItem, 5),
            _ => null,
        };

        public void Give(EntityId player, uint item, int count, Action<int> given)
        {
            var got = Math.Min(count, Room);
            Room -= got;
            Given.Add((player, item, count));
            if (DelayGive) FinishGive = given;
            else given(got);
        }

        public bool InGame(EntityId player) => !Left;
    }

    private static Voxel[] Of(byte material, int n) => [.. Enumerable.Repeat(Voxel.Of(material), n)];

    private static BlastShot Shot(double x, uint template = 0x1ddb5ab5) => new(Player, new WorldPosition(x, 888.5, 1153.75), 2.5f, Hit, template);

    private static (BlastMining Blast, FakeWorld World, List<string> Lines, List<(BlastShot Shot, string? Why, IReadOnlyDictionary<byte, long> Removed, IReadOnlyList<(uint Item, int Count)> Given)> Ran) Rig()
    {
        var world = new FakeWorld();
        var lines = new List<string>();
        var blast = new BlastMining(lines.Add, world);
        var ran = new List<(BlastShot, string?, IReadOnlyDictionary<byte, long>, IReadOnlyList<(uint, int)>)>();
        blast.Ran = (s, why, removed, given) => ran.Add((s, why, removed, given));
        return (blast, world, lines, ran);
    }

    /// <summary>Its dig's terraforming call ran (what the handler notes for blast mining's own digs).</summary>
    private static void Ran(BlastMining blast, BlastShot s) =>
        blast.DugAt(BlastRules.FixedOf(s.At.X), BlastRules.FixedOf(s.At.Y), BlastRules.FixedOf(s.At.Z));

    [Fact]
    public void A_taken_blast_is_dug_again_and_gives_the_ground_it_removed()
    {
        var (blast, world, _, ran) = Rig();
        world.Cells[10] = Of(Dirt, 6);
        var s = Shot(10);
        Assert.True(blast.Offer(s));
        Assert.Equal(1, blast.Taken);
        blast.Step();                         // read, then dug again
        Assert.Equal(1, blast.Dug);
        Assert.Equal(s, Assert.Single(world.Dug));
        Ran(blast, s);
        blast.Step();                         // its call ran in this step: the cells are read in the next
        Assert.Empty(ran);
        blast.Step();
        var r = Assert.Single(ran);
        Assert.Null(r.Why);
        Assert.Equal(4 * 255, r.Removed[Dirt]);
        Assert.Equal((DirtItem, 2), Assert.Single(r.Given));   // 4 cells at 2 per item
        Assert.Equal((Player, DirtItem, 2), Assert.Single(world.Given));
        Assert.Equal(2, blast.Items);
        Assert.Equal(0, blast.Short);
    }

    [Fact]
    public void A_dig_whose_call_is_not_seen_is_read_after_the_wait()
    {
        var (blast, world, _, ran) = Rig();
        world.Cells[10] = Of(Stone, 10);
        world.DigCells = 10;
        blast.Offer(Shot(10));
        for (var i = 0; i < BlastMining.MaxWaitSteps; i++) blast.Step();
        Assert.Empty(ran);
        blast.Step();
        Assert.Equal((StoneItem, 2), Assert.Single(Assert.Single(ran).Given));
    }

    [Fact]
    public void What_is_left_of_an_item_waits_for_the_players_next_blast()
    {
        var (blast, world, _, ran) = Rig();
        world.DigCells = 3;
        for (var k = 0; k < 2; k++)
        {
            var s = Shot(10 + k);
            world.Cells[10 + k] = Of(Dirt, 3);
            blast.Offer(s);
            blast.Step();
            Ran(blast, s);
            blast.Step();
            blast.Step();
        }
        Assert.Equal(2, ran.Count);
        Assert.Equal(1, Assert.Single(ran[0].Given).Count);   // 3 cells: one item, one cell kept
        Assert.Equal(2, Assert.Single(ran[1].Given).Count);   // 3 + 1 cells: two items
        Assert.Equal(3, blast.Items);
    }

    [Fact]
    public void Overlapping_digs_wait_for_each_other_so_each_counts_its_own()
    {
        var (blast, world, _, ran) = Rig();
        world.Cells[10] = Of(Dirt, 8);
        var a = Shot(10.2);
        var b = Shot(10.4);   // the same box
        blast.Offer(a);
        blast.Offer(b);
        blast.Step();
        Assert.Equal(1, blast.Dug);           // b waits
        Ran(blast, a);
        blast.Step();
        blast.Step();                         // a counted, then b starts in the same step
        Assert.Single(ran);
        Assert.Equal(2, blast.Dug);
        Ran(blast, b);
        blast.Step();
        blast.Step();
        Assert.Equal(2, ran.Count);
        Assert.Equal(4 * 255, ran[0].Removed[Dirt]);
        Assert.Equal(4 * 255, ran[1].Removed[Dirt]);
    }

    [Fact]
    public void Ground_only_building_blocks_give_nothing()
    {
        var (blast, world, _, ran) = Rig();
        world.Cells[10] = Of(Wall, 4);
        var s = Shot(10);
        blast.Offer(s);
        blast.Step();
        Ran(blast, s);
        blast.Step();
        blast.Step();
        var r = Assert.Single(ran);
        Assert.Empty(r.Removed);
        Assert.Empty(r.Given);
        Assert.Empty(world.Given);
    }

    [Fact]
    public void A_dig_that_cannot_start_is_counted_and_said_once()
    {
        var (blast, world, lines, ran) = Rig();
        world.Cells[10] = Of(Dirt, 4);
        world.Cells[20] = Of(Dirt, 4);
        world.DigFails = "no spawn";
        blast.Offer(Shot(10));
        blast.Offer(Shot(20));
        blast.Step();
        Assert.Equal(2, blast.Failed);
        Assert.Equal(0, blast.Dug);
        Assert.All(ran, r => Assert.Equal("no spawn", r.Why));
        Assert.Single(lines, l => l.Contains("could not be dug", StringComparison.Ordinal));
        Assert.Empty(world.Given);
    }

    [Fact]
    public void Unreadable_cells_still_dig_but_count_nothing()
    {
        var (blast, world, _, ran) = Rig();
        world.Cells[10] = Of(Dirt, 4);
        world.Unreadable = true;
        var s = Shot(10);
        blast.Offer(s);
        blast.Step();
        Assert.Single(world.Dug);
        Ran(blast, s);
        blast.Step();
        blast.Step();
        Assert.Equal(1, blast.Unread);
        Assert.NotNull(Assert.Single(ran).Why);
        Assert.Empty(world.Given);
    }

    [Fact]
    public void A_player_who_left_gets_nothing_and_keeps_no_part()
    {
        var (blast, world, _, ran) = Rig();
        world.Cells[10] = Of(Dirt, 4);
        world.Left = true;
        var s = Shot(10);
        blast.Offer(s);
        blast.Step();
        Ran(blast, s);
        blast.Step();
        blast.Step();
        var r = Assert.Single(ran);
        Assert.Equal(4 * 255, r.Removed[Dirt]);
        Assert.Empty(r.Given);
        Assert.Empty(world.Given);
    }

    [Fact]
    public void Overflow_that_cannot_drop_is_counted_short()
    {
        var (blast, world, _, _) = Rig();
        world.Cells[10] = Of(Dirt, 8);
        world.DigCells = 8;
        world.Room = 3;
        world.DropFails = true;
        var s = Shot(10);
        blast.Offer(s);
        blast.Step();
        Ran(blast, s);
        blast.Step();
        blast.Step();
        Assert.Equal(3, blast.Items);
        Assert.Equal(1, blast.Short);
    }

    [Fact]
    public void A_full_queue_leaves_the_blast_to_the_game()
    {
        var (blast, _, _, _) = Rig();
        for (var i = 0; i < BlastMining.MaxPending; i++) Assert.True(blast.Offer(Shot(i)));
        Assert.False(blast.Offer(Shot(999)));
        Assert.Equal(1, blast.Full);
        Assert.Equal(BlastMining.MaxPending, blast.Taken);
    }

    [Fact]
    public void Waiting_and_running_digs_still_use_queue_capacity()
    {
        var (blast, world, _, _) = Rig();
        world.Cells[10] = Of(Dirt, 1000);
        for (var i = 0; i < BlastMining.MaxPending; i++) Assert.True(blast.Offer(Shot(10)));
        blast.Step();   // one flying, the others waiting on its cells
        Assert.False(blast.Offer(Shot(20)));
    }

    [Fact]
    public void One_step_starts_at_most_eight_digs()
    {
        var (blast, world, _, _) = Rig();
        for (var i = 0; i < BlastMining.MaxPending; i++)
        {
            world.Cells[i] = Of(Dirt, 4);
            Assert.True(blast.Offer(Shot(i)));
        }
        blast.Step();
        Assert.Equal(8, world.Dug.Count);
    }

    [Fact]
    public void Bag_overflow_falls_at_the_blast_instead_of_being_lost()
    {
        var (blast, world, _, _) = Rig();
        world.Cells[10] = Of(Dirt, 8);
        world.DigCells = 8;
        world.Room = 3;
        var s = Shot(10);
        blast.Offer(s);
        blast.Step();
        Ran(blast, s);
        blast.Step();
        blast.Step();
        Assert.Equal((DirtItem, 1, s.At), Assert.Single(world.Dropped));
        Assert.Equal(0, blast.Short);
    }

    [Fact]
    public void A_give_completed_after_the_world_stopped_drops_nothing()
    {
        var (blast, world, _, _) = Rig();
        world.Cells[10] = Of(Dirt, 4);
        world.DelayGive = true;
        var s = Shot(10);
        blast.Offer(s);
        blast.Step();
        Ran(blast, s);
        blast.Step();
        blast.Step();
        Assert.NotNull(world.FinishGive);
        blast.Stop();
        world.FinishGive(0);
        Assert.Empty(world.Dropped);
        Assert.Equal(0, blast.Short);
    }

    [Fact]
    public void Finished_digs_release_capacity()
    {
        var (blast, world, _, _) = Rig();
        world.Cells[10] = Of(Dirt, 4);
        var s = Shot(10);
        blast.Offer(s);
        blast.Step();
        Ran(blast, s);
        blast.Step();
        blast.Step();
        for (var i = 0; i < BlastMining.MaxPending; i++) Assert.True(blast.Offer(Shot(10)));
        Assert.False(blast.Offer(Shot(10)));
        blast.Stop();
        for (var i = 0; i < BlastMining.MaxPending; i++) Assert.True(blast.Offer(Shot(10)));
        Assert.False(blast.Offer(Shot(10)));
    }

    [Fact]
    public void Stop_drops_queued_and_running_digs()
    {
        var (blast, world, _, ran) = Rig();
        world.Cells[10] = Of(Dirt, 4);
        blast.Offer(Shot(10));
        blast.Step();
        blast.Offer(Shot(20));
        blast.Stop();
        for (var i = 0; i <= BlastMining.MaxWaitSteps; i++) blast.Step();
        Assert.Empty(ran);
        Assert.Single(world.Dug);
        Assert.Empty(blast.Players);
    }

    [Fact]
    public void The_players_set_is_replaced_only_when_it_changed()
    {
        var (blast, _, _, _) = Rig();
        blast.SetPlayers([16u, 17u]);
        var first = blast.Players;
        blast.SetPlayers([17u, 16u]);
        Assert.Same(first, blast.Players);
        blast.SetPlayers([16u]);
        Assert.Equal(new uint[] { 16 }, blast.Players);
    }
}
