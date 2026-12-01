// SPDX-License-Identifier: MIT
// 0.2.17: who put a prop there decides before its template does. The game marks what a player built (the saved UsedItem
// component; Kiln's Build.Prop flag Placed): such a prop is never smashed, inside or outside a base, whatever the
// switches (owner 2026-11-30). A prop of a buildable-looking template the world placed (a ruin's barrel, a village's
// bale) counts as plain: smashed with the plain ones around it, "Also buildable furniture" on or off, still never near a
// base (HadToRegister: a barrel stack with "Also buildable furniture" off lost one or two barrels and kept the rest).
// Without kiln.build (Origin Unknown) everything is as in 0.2.16. And the one-time notices: the first time buildable
// furniture in reach is left, the player's game is told once per world session; the game shows it once ever.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.Smash;

public sealed class SmashOriginTests
{
    private static readonly Guid TSmash = new("00000000-0000-0000-0000-00000000b001");
    private static readonly Guid TShared = new("00000000-0000-0000-0000-00000000b002");
    private static readonly Guid TStone = new("00000000-0000-0000-0000-00000000b003");
    private static readonly Guid TStoneShared = new("00000000-0000-0000-0000-00000000b006");
    private static readonly Guid THiveShared = new("00000000-0000-0000-0000-00000000b007");

    private static readonly EntityId Player = new(1);
    private static readonly WorldPosition Here = new(0, 0, 0);

    private static SmashTable Table() => SmashTable.Parse(new StringReader(
        $"{TSmash}\tsmash\tA\n{TShared}\tshared\tB\n{TStone}\tstone\tC\n{TStoneShared}\tstone-shared\tF\n{THiveShared}\tbeehive-shared\tG\n"));

    private sealed class FakeWorld : ISmashWorld
    {
        public readonly List<SmashTarget> Entities = [];
        public readonly Dictionary<EntityId, PropOrigin> Origins = new();
        public readonly List<EntityId> Hits = [];
        public bool BuildZone;
        /// <summary>False: the world has no answer of its own (the interface's default, as an older ISmashWorld).</summary>
        public bool Knows = true;
        public int OriginCalls;

        public EntityId Add(Guid template, double x, PropOrigin origin, double y = 0, long? stamp = null)
        {
            var e = new EntityId((uint)(100 + Entities.Count));
            Entities.Add(new SmashTarget(e, template, 1, new WorldPosition(x, y, 0), stamp ?? Entities.Count + 1));
            Origins[e] = origin;
            return e;
        }

        /// <summary>The entity went away and the game handed its id to another one (same SpawnTime: both came from the
        /// save, which gives none).</summary>
        public void Reuse(EntityId e, Guid template, double x, PropOrigin origin, long stamp)
        {
            var i = Entities.FindIndex(t => t.Entity == e);
            Entities[i] = new SmashTarget(e, template, 1, new WorldPosition(x, 0, 0), stamp);
            Origins[e] = origin;
        }

        public IReadOnlyList<EntityId> Candidates() => Entities.Select(t => t.Entity).ToList();
        public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) =>
            Entities.Where(t => t.Position.DistanceTo(at) <= radius).OrderBy(t => t.Position.DistanceTo(at)).Select(t => t.Entity).ToList();
        public SmashTarget? Inspect(EntityId entity) => Entities.FirstOrDefault(t => t.Entity == entity) is { Template: var g } t && g != Guid.Empty ? t : null;
        public long SpawnStamp(EntityId entity) => Entities.FirstOrDefault(t => t.Entity == entity).Stamp;
        public WorldPosition? PositionOf(EntityId entity) => Entities.FirstOrDefault(t => t.Entity == entity) is { Template: var g } t && g != Guid.Empty ? t.Position : null;
        public bool InSaveZone(EntityId player) => false;
        public bool NearBuildZone(EntityId player) => BuildZone;
        public void Hit(EntityId player, in SmashTarget target, SmashKind kind) => Hits.Add(target.Entity);
        public bool SightAvailable => false;
        public Sight LineOfSight(EntityId player, EntityId target, double toHeight) => Sight.Visible;

        public PropOrigin Origin(EntityId entity)
        {
            OriginCalls++;
            return Knows ? Origins.GetValueOrDefault(entity) : PropOrigin.Unknown;
        }
    }

    private long _now = 1_000_000;
    private readonly FakeWorld _world = new();
    private readonly global::KilnAutoLoot.Server.Smash _smash;
    private readonly List<SmashNotice> _notices = [];

    public SmashOriginTests()
    {
        _smash = new global::KilnAutoLoot.Server.Smash(null!, _world, () => _now, Table, () => 0);
        _smash.Notice = (_, n) => _notices.Add(n);
    }

    private static PersonalSettings S(bool buildables) => new() { Radius = 15f, SmashBuildables = buildables };

    private void Run(PersonalSettings s)
    {
        _smash.BeginStep(1);
        _smash.Run(Player, Here, s, new ServerLimits());
        _now += 2000;
    }

    // ---- the rule table: SmashRules.Wants with an origin

    private static readonly SmashSwitches On = new(true, 15, Buildables: true, Stones: true, Trees: true, Hives: true);
    private static readonly SmashSwitches BuildablesOff = On with { Buildables = false };

    [Theory]
    // kind, buildables switch, near a build zone, origin -> smashed
    [InlineData((byte)SmashKind.Shared, false, false, (byte)PropOrigin.World, true)]    // HTR's stack: the world's barrel breaks with the switch off
    [InlineData((byte)SmashKind.Shared, true, false, (byte)PropOrigin.World, true)]
    [InlineData((byte)SmashKind.Shared, false, true, (byte)PropOrigin.World, false)]    // the build-zone check stays on top
    [InlineData((byte)SmashKind.Shared, true, true, (byte)PropOrigin.World, false)]
    [InlineData((byte)SmashKind.StoneShared, false, false, (byte)PropOrigin.World, true)]
    [InlineData((byte)SmashKind.StoneShared, true, false, (byte)PropOrigin.World, true)]
    [InlineData((byte)SmashKind.StoneShared, false, true, (byte)PropOrigin.World, false)]
    [InlineData((byte)SmashKind.StoneShared, true, true, (byte)PropOrigin.World, false)]
    [InlineData((byte)SmashKind.Shared, false, false, (byte)PropOrigin.Placed, false)]  // a player's piece: never
    [InlineData((byte)SmashKind.Shared, true, false, (byte)PropOrigin.Placed, false)]   // ...also with the switch on (stricter than 0.2.16)
    [InlineData((byte)SmashKind.Shared, true, true, (byte)PropOrigin.Placed, false)]
    [InlineData((byte)SmashKind.StoneShared, false, false, (byte)PropOrigin.Placed, false)]
    [InlineData((byte)SmashKind.StoneShared, true, false, (byte)PropOrigin.Placed, false)]
    [InlineData((byte)SmashKind.StoneShared, true, true, (byte)PropOrigin.Placed, false)]
    [InlineData((byte)SmashKind.Smash, true, false, (byte)PropOrigin.Placed, false)]    // whatever its template says
    [InlineData((byte)SmashKind.Shared, false, false, (byte)PropOrigin.Unknown, false)] // no kiln.build: 0.2.16's rule
    [InlineData((byte)SmashKind.Shared, true, false, (byte)PropOrigin.Unknown, true)]
    [InlineData((byte)SmashKind.Shared, true, true, (byte)PropOrigin.Unknown, false)]
    [InlineData((byte)SmashKind.StoneShared, false, false, (byte)PropOrigin.Unknown, false)]
    [InlineData((byte)SmashKind.StoneShared, true, false, (byte)PropOrigin.Unknown, true)]
    [InlineData((byte)SmashKind.Smash, false, true, (byte)PropOrigin.World, true)]      // a plain prop: as before
    [InlineData((byte)SmashKind.Shared, true, false, (byte)PropOrigin.Unsure, false)]   // kiln.build had no answer: kept safe
    [InlineData((byte)SmashKind.StoneShared, true, false, (byte)PropOrigin.Unsure, false)]
    [InlineData((byte)SmashKind.BeehiveShared, true, false, (byte)PropOrigin.Unsure, false)]
    [InlineData((byte)SmashKind.Smash, true, false, (byte)PropOrigin.Unsure, true)]     // no item places a plain template
    public void Origin_decides_before_the_template(byte kind, bool buildables, bool near, byte origin, bool smashed)
    {
        var sw = buildables ? On : BuildablesOff;
        Assert.Equal(smashed, SmashRules.Wants((SmashKind)kind, sw, () => near, (PropOrigin)origin));
    }

    [Fact]
    public void Placed_props_stay_whatever_the_switches_and_the_constant_says_so()
    {
        Assert.False(SmashRules.SmashPlacedWithBuildables);
        foreach (var kind in Enum.GetValues<SmashKind>())
        foreach (var b in new[] { false, true })
        foreach (var near in new[] { false, true })
            Assert.False(SmashRules.Wants(kind, On with { Buildables = b }, () => near, PropOrigin.Placed));
    }

    [Fact]
    public void World_stone_furniture_still_needs_the_stones_switch()
    {
        Assert.False(SmashRules.Wants(SmashKind.StoneShared, On with { Stones = false }, () => false, PropOrigin.World));
    }

    [Theory]
    [InlineData(true, false, false, true)]    // hives on: smashed away from a base
    [InlineData(true, false, true, false)]    // never near a base
    [InlineData(false, true, false, true)]    // only felling: as a tree, away from a base
    [InlineData(false, false, false, false)]  // neither switch
    public void A_world_hive_of_a_buildable_template_counts_as_a_plain_hive(bool hives, bool trees, bool near, bool smashed)
    {
        var sw = BuildablesOff with { Hives = hives, Trees = trees };
        Assert.Equal(smashed, SmashRules.Wants(SmashKind.BeehiveShared, sw, () => near, PropOrigin.World));
    }

    [Fact]
    public void Without_an_origin_every_kind_answers_as_in_0_2_16()
    {
        foreach (var kind in Enum.GetValues<SmashKind>())
        foreach (var b in new[] { false, true })
        foreach (var near in new[] { false, true })
        {
            var sw = On with { Buildables = b };
            Assert.Equal(SmashRules.Wants(kind, sw, () => near), SmashRules.Wants(kind, sw, () => near, PropOrigin.Unknown));
        }
    }

    // ---- Smash.Run with the origin read from the world

    [Fact]
    public void HadToRegisters_mixed_stack_is_smashed_whole_with_the_switch_off()
    {
        var a = _world.Add(TSmash, 2, PropOrigin.World);
        var b = _world.Add(TShared, 2.2, PropOrigin.World);
        var c = _world.Add(TSmash, 2.4, PropOrigin.World);
        var d = _world.Add(TShared, 2.6, PropOrigin.World);
        Run(S(buildables: false));
        Assert.Equal([a, b, c, d], _world.Hits);
    }

    [Fact]
    public void A_players_barrel_beside_a_ruins_barrels_stays_with_the_switch_on()
    {
        var ruin = _world.Add(TShared, 2, PropOrigin.World);
        var mine = _world.Add(TShared, 2.5, PropOrigin.Placed);
        var plain = _world.Add(TSmash, 3, PropOrigin.World);
        Run(S(buildables: true));
        Run(S(buildables: true));
        Assert.Contains(ruin, _world.Hits);
        Assert.Contains(plain, _world.Hits);
        Assert.DoesNotContain(mine, _world.Hits);
    }

    [Fact]
    public void Near_a_base_a_world_barrel_of_a_buildable_template_still_stays()
    {
        _world.BuildZone = true;
        var shared = _world.Add(TShared, 2, PropOrigin.World);
        var plain = _world.Add(TSmash, 3, PropOrigin.World);
        Run(S(buildables: false));
        Assert.Equal([plain], _world.Hits);
        Assert.DoesNotContain(shared, _world.Hits);
    }

    [Fact]
    public void Without_kiln_build_the_switch_decides_as_in_0_2_16()
    {
        _world.Knows = false;
        var plain = _world.Add(TSmash, 2, PropOrigin.World);
        var shared = _world.Add(TShared, 3, PropOrigin.World);
        var placed = _world.Add(TShared, 4, PropOrigin.Placed);
        Run(S(buildables: false));
        Assert.Equal([plain], _world.Hits);
        _world.Hits.Clear();
        _now += 60_000;
        Run(S(buildables: true));
        Assert.Contains(shared, _world.Hits);
        Assert.Contains(placed, _world.Hits);   // 0.2.16 could not tell: the switch decided
    }

    [Fact]
    public void The_origin_is_read_once_per_target_and_kept_while_it_stays_in_reach()
    {
        _world.Add(TShared, 2, PropOrigin.Placed);
        _world.Add(TShared, 3, PropOrigin.Placed);
        for (var i = 0; i < 5; i++) Run(S(buildables: true));
        Assert.Equal(2, _world.OriginCalls);
    }

    [Fact]
    public void A_world_props_id_handed_to_a_players_piece_is_read_again_before_the_hit()
    {
        // the ruin's barrel is seen (template and origin kept) but left by the height window; then it goes away and a
        // player's piece loaded from the save takes its id (SpawnTime 0 for both): the kept answer belongs to the barrel
        var s = S(buildables: true);
        s.HeightAbove = 2;
        var e = _world.Add(TShared, 2, PropOrigin.World, y: 5, stamp: 0);
        Run(s);
        Assert.Empty(_world.Hits);
        _world.Reuse(e, TShared, 2, PropOrigin.Placed, stamp: 0);
        Run(s);
        Run(s);
        Assert.Empty(_world.Hits);
    }

    [Fact]
    public void A_plain_template_kept_for_an_id_now_on_a_players_chest_is_not_hit()
    {
        // the same with a plain barrel: the chest is no smash target at all, but the kept template says barrel
        var s = S(buildables: false);
        s.HeightAbove = 2;
        var e = _world.Add(TSmash, 2, PropOrigin.World, y: 5, stamp: 0);
        Run(s);
        _world.Reuse(e, TSmash, 2, PropOrigin.Placed, stamp: 0);
        Run(s);
        Assert.Empty(_world.Hits);
    }

    [Fact]
    public void A_kept_world_origin_that_still_holds_is_smashed()
    {
        var s = S(buildables: false);
        s.HeightAbove = 2;
        var e = _world.Add(TShared, 2, PropOrigin.World, y: 5, stamp: 0);
        Run(s);
        _world.Reuse(e, TShared, 2, PropOrigin.World, stamp: 0);   // the player stepped up to it: now in the window
        Run(s);
        Assert.Equal([e], _world.Hits);
    }

    [Fact]
    public void A_prop_kiln_build_had_no_answer_for_is_left_and_logged_without_a_notice()
    {
        var notes = new List<string>();
        _smash.Skipped = (_, _, why) => notes.Add(why);
        var unsure = _world.Add(TShared, 2, PropOrigin.Unsure);
        var plain = _world.Add(TSmash, 3, PropOrigin.Unsure);
        Run(S(buildables: true));
        Assert.Equal([plain], _world.Hits);
        Assert.DoesNotContain(unsure, _world.Hits);
        Assert.Equal([global::KilnAutoLoot.Server.Smash.UnsureNote], notes);
        Assert.Empty(_notices);
    }

    // ---- the notices (once per player and world session from the server; the game shows each once ever)

    [Fact]
    public void A_players_furniture_left_away_from_a_base_tells_the_player_once()
    {
        _world.Add(TShared, 2, PropOrigin.Placed);
        _world.Add(TShared, 3, PropOrigin.Placed);
        Run(S(buildables: true));
        Run(S(buildables: true));
        Assert.Equal([SmashNotice.PlayerBuilt], _notices);
    }

    [Fact]
    public void A_players_furniture_near_a_base_is_no_news()
    {
        _world.BuildZone = true;
        _world.Add(TShared, 2, PropOrigin.Placed);
        Run(S(buildables: true));
        Assert.Empty(_notices);
    }

    [Fact]
    public void Without_kiln_build_furniture_left_by_the_switch_tells_the_player_once()
    {
        _world.Knows = false;
        _world.Add(TShared, 2, PropOrigin.World);
        _world.Add(TStoneShared, 3, PropOrigin.World);
        Run(S(buildables: false));
        Run(S(buildables: false));
        Assert.Equal([SmashNotice.BuildablesOff], _notices);
    }

    [Fact]
    public void Without_kiln_build_the_switch_notice_waits_until_the_switch_would_help()
    {
        // near a base the switch would not smash it either: "To smash it too: turn it on" would be wrong there
        _world.Knows = false;
        _world.BuildZone = true;
        _world.Add(TShared, 2, PropOrigin.World);
        Run(S(buildables: false));
        Assert.Empty(_notices);
        _world.BuildZone = false;
        Run(S(buildables: false));
        Assert.Equal([SmashNotice.BuildablesOff], _notices);
    }

    [Fact]
    public void World_furniture_smashed_as_plain_tells_nothing()
    {
        _world.Add(TShared, 2, PropOrigin.World);
        Run(S(buildables: false));
        Assert.Single(_world.Hits);
        Assert.Empty(_notices);
    }

    [Fact]
    public void The_notices_start_again_with_the_next_world()
    {
        _world.Add(TShared, 2, PropOrigin.Placed);
        Run(S(buildables: true));
        _smash.Stop();
        Run(S(buildables: true));
        Assert.Equal([SmashNotice.PlayerBuilt, SmashNotice.PlayerBuilt], _notices);
    }

    [Fact]
    public void A_player_who_takes_a_left_players_entity_id_is_told_too()
    {
        // the game hands a leaving player's id to the next one: the server's once-a-session must not skip them (the game
        // itself shows each notice once ever)
        _world.Add(TShared, 2, PropOrigin.Placed);
        Run(S(buildables: true));
        _smash.PlayerLeft(Player);   // dead or loading (LootServer calls this every step then): still told
        Run(S(buildables: true));
        Assert.Equal([SmashNotice.PlayerBuilt], _notices);
        _smash.PlayerGone(Player);   // left the world
        Run(S(buildables: true));
        Assert.Equal([SmashNotice.PlayerBuilt, SmashNotice.PlayerBuilt], _notices);
    }

    [Fact]
    public void The_counter_log_names_why_a_players_piece_stayed()
    {
        var notes = new List<string>();
        _smash.Skipped = (_, _, why) => notes.Add(why);
        _world.Add(TShared, 2, PropOrigin.Placed);
        Run(S(buildables: true));
        Run(S(buildables: true));
        Assert.Equal([global::KilnAutoLoot.Server.Smash.PlacedNote], notes);
    }
}
