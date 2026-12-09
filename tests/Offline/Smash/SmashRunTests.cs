// SPDX-License-Identifier: MIT
// Smash.Run's rules against a fake game layer: switches, limits, save zone, build zone, radius, the
// 4-per-step cap and the retry memory.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.Smash;

public sealed class SmashRunTests
{
    private static readonly Guid TSmash = new("00000000-0000-0000-0000-00000000a001");
    private static readonly Guid TShared = new("00000000-0000-0000-0000-00000000a002");
    private static readonly Guid TStone = new("00000000-0000-0000-0000-00000000a003");
    private static readonly Guid TTree = new("00000000-0000-0000-0000-00000000a004");
    private static readonly Guid THive = new("00000000-0000-0000-0000-00000000a005");
    private static readonly Guid TStoneShared = new("00000000-0000-0000-0000-00000000a006");
    private static readonly Guid THiveShared = new("00000000-0000-0000-0000-00000000a007");
    private static readonly Guid TUnknown = new("00000000-0000-0000-0000-00000000afff");

    private static readonly EntityId Player = new(1);
    private static readonly WorldPosition Origin = new(0, 0, 0);

    // 0.2.24: what the trees give (item ids): TTree logs, twigs and resin; TPalm palm wood; TTreeUnknown nothing known
    private static readonly Guid TPalm = new("00000000-0000-0000-0000-00000000a008");
    private static readonly Guid TTreeUnknown = new("00000000-0000-0000-0000-00000000a009");
    private const uint Logs = 722268629, Twigs = 1798662696, Resin = 4109728689, PalmWood = 2955233340;

    private static SmashTable Table() => SmashTable.FromKinds(SmashTable.Parse(new StringReader(
        $"# test\n{TSmash}\tsmash\tA\n{TShared}\tshared\tB\n{TStone}\tstone\tC\n{TTree}\ttree\tD\n{THive}\tbeehive\tE\n" +
        $"{TStoneShared}\tstone-shared\tF\n{THiveShared}\tbeehive-shared\tG\n{TPalm}\ttree\tH\n{TTreeUnknown}\ttree\tI\n")).All,
        new Dictionary<Guid, IReadOnlyList<uint>> { [TTree] = [Logs, Twigs, Resin], [TPalm] = [PalmWood] });

    private sealed class FakeWorld : ISmashWorld
    {
        public readonly List<SmashTarget> Entities = [];
        public readonly List<(EntityId Player, EntityId Target, SmashKind Kind)> Hits = [];
        public bool SaveZone, BuildZone;
        public readonly List<(WorldPosition Center, float Half, bool Abandoned)> AltarBases = [];
        public int InAltarBaseCalls;
        public bool InAltarBase(WorldPosition at)
        {
            InAltarBaseCalls++;
            return AltarBases.Any(b => !b.Abandoned &&
                Math.Abs(at.X - b.Center.X) <= b.Half && Math.Abs(at.Y - b.Center.Y) <= b.Half && Math.Abs(at.Z - b.Center.Z) <= b.Half);
        }
        public int CandidateCalls, BuildZoneCalls;
        /// <summary>The work clock (microseconds): each Inspect costs InspectCostMicros.</summary>
        public long Micros, InspectCostMicros;
        public int InspectCalls;
        public readonly Dictionary<EntityId, long> SpawnStamps = new();
        public long SpawnStamp(EntityId entity) => SpawnStamps.GetValueOrDefault(entity);

        public EntityId Add(Guid template, double x, ulong serial = 1, double y = 0)
        {
            var e = new EntityId((uint)(100 + Entities.Count));
            Entities.Add(new SmashTarget(e, template, serial, new WorldPosition(x, y, 0)));
            SpawnStamps[e] = Entities.Count;
            return e;
        }

        /// <summary>Line of sight: on unless SightOn is false; each target visible unless SightOf says otherwise; each
        /// call costs SightCostMicros on the work clock.</summary>
        public bool SightOn = true;
        public readonly Dictionary<EntityId, Sight> SightOf = new();
        public int SightCalls;
        public long SightCostMicros;
        public bool SightAvailable => SightOn;
        public Sight LineOfSight(EntityId player, EntityId target, double toHeight)
        {
            SightCalls++;
            Micros += SightCostMicros;
            return SightOf.TryGetValue(target, out var v) ? v : Sight.Visible;
        }

        public IReadOnlyList<EntityId> Candidates() { CandidateCalls++; return Entities.Select(t => t.Entity).ToList(); }

        // nearest first, as Nearby.Within
        public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) =>
            candidates.Select(Find).Where(t => t is { } x && x.Position.DistanceTo(at) <= radius)
                .OrderBy(t => t!.Value.Position.DistanceTo(at)).Select(t => t!.Value.Entity).ToList();

        public SmashTarget? Inspect(EntityId entity)
        {
            InspectCalls++;
            Micros += InspectCostMicros;
            return Find(entity) is { } target ? target with { Stamp = SpawnStamp(entity) } : null;
        }

        public WorldPosition? PositionOf(EntityId entity) => Find(entity)?.Position;

        private SmashTarget? Find(EntityId entity)
        {
            foreach (var t in Entities) if (t.Entity == entity) return t;
            return null;
        }

        public bool InSaveZone(EntityId player) => SaveZone;
        public bool NearBuildZone(EntityId player) { BuildZoneCalls++; return BuildZone; }
        public void Hit(EntityId player, in SmashTarget target, SmashKind kind) => Hits.Add((player, target.Entity, kind));
        public void Despawn(EntityId e) => Entities.RemoveAll(t => t.Entity == e);
    }

    private long _now = 1_000_000;
    private readonly FakeWorld _world = new();
    private readonly global::KilnAutoLoot.Server.Smash _smash;

    public SmashRunTests() => _smash = new global::KilnAutoLoot.Server.Smash(null!, _world, () => _now, Table, () => _world.Micros);

    // ---- the run budget (HadToRegister 2026-11-20: a 3.6 s step on arriving in a village)

    [Fact]
    public void A_village_of_2000_props_new_to_the_mod_is_looked_at_within_the_budget_per_run()
    {
        const long cost = 500;
        _world.InspectCostMicros = cost;
        for (var i = 0; i < 2000; i++) _world.Add(TUnknown, 1 + (i % 140) / 10.0);   // nothing to hit: every one is looked at
        var before = _world.Micros;
        Run(S());
        Assert.True(_world.Micros - before <= global::KilnAutoLoot.Server.Smash.RunBudgetMicros + cost, $"{_world.Micros - before} us");
        var looked = _world.InspectCalls;
        Assert.True(looked < 2000);
        // later runs go on with the rest, and what was read once is not read again
        for (var i = 0; i < 400 && _world.InspectCalls < 2000; i++) { _now += 1000; Run(S()); }
        Assert.Equal(2000, _world.InspectCalls);
    }

    [Fact]
    public void A_run_stops_looking_once_it_has_the_four_nearest_wanted_targets()
    {
        for (var i = 0; i < 200; i++) _world.Add(TSmash, 1 + i * 0.05);
        Run(S());
        Assert.Equal(4, _world.Hits.Count);
        Assert.Equal(4, _world.InspectCalls);
        Assert.Equal(_world.Entities.Take(4).Select(t => t.Entity), _world.Hits.Select(h => h.Target));
    }

    [Fact]
    public void A_target_read_once_is_not_read_again_while_it_stays_in_reach()
    {
        _world.Add(TUnknown, 2);
        _world.Add(TUnknown, 3);
        Run(S());
        for (var i = 0; i < 5; i++) { _now += 1000; Run(S()); }
        Assert.Equal(2, _world.InspectCalls);
    }

    private static PersonalSettings S(Action<PersonalSettings>? change = null)
    {
        var s = new PersonalSettings { Radius = 15f };
        change?.Invoke(s);
        return s;
    }

    /// <summary>One server step with a new pass (each run its own step, as LootServer.SmashStep starts it).</summary>
    private void Run(PersonalSettings s, ServerLimits? limits = null)
    {
        _smash.BeginStep(1);
        _smash.Run(Player, Origin, s, limits ?? new ServerLimits());
    }

    private bool HitOnce(Guid template, PersonalSettings s, ServerLimits? limits = null)
    {
        var e = _world.Add(template, 3);
        Run(s, limits);
        return _world.Hits.Any(h => h.Target == e);
    }

    [Fact] public void Smash_kind_is_hit() => Assert.True(HitOnce(TSmash, S()));

    // ---- 0.2.8: line of sight decides what is in reach; the height window is the fallback

    [Fact]
    public void A_prop_out_of_sight_is_not_smashed_where_line_of_sight_decides()
    {
        var hidden = _world.Add(TSmash, 2);
        _world.SightOf[hidden] = Sight.Hidden;
        var seen = _world.Add(TSmash, 3);
        Run(S());
        Assert.Equal([seen], _world.Hits.Select(h => h.Target));
    }

    [Fact]
    public void A_prop_below_in_plain_view_is_smashed_and_the_height_window_holds_only_without_line_of_sight()
    {
        var below = _world.Add(TSmash, 2, y: -6);
        Run(S(s => s.HeightBelow = 4));
        Assert.Contains(_world.Hits, h => h.Target == below);

        _world.Hits.Clear();
        _world.SightOn = false;   // a game or server that cannot check line of sight
        _now += 60_000;
        Run(S(s => s.HeightBelow = 4));
        Assert.Empty(_world.Hits);
    }

    [Fact]
    public void Smash_line_of_sight_checks_stay_inside_the_run_budget_and_are_kept_a_moment()
    {
        const long cost = 600;
        _world.SightCostMicros = cost;
        for (var i = 0; i < 300; i++) _world.SightOf[_world.Add(TSmash, 1 + i * 0.04)] = Sight.Hidden;
        var before = _world.Micros;
        Run(S());
        // at most one target's look beyond the budget: a hidden one takes two rays (its body, then the point above)
        Assert.True(_world.Micros - before <= global::KilnAutoLoot.Server.Smash.RunBudgetMicros + 2 * cost, $"{_world.Micros - before} us");
        var calls = _world.SightCalls;
        _now += 500;
        Run(S());                 // half a second later: the answers are kept, the run goes on past them
        Assert.True(_world.SightCalls - calls <= calls, $"{_world.SightCalls - calls} new calls after {calls}");
        Assert.Empty(_world.Hits);
    }

    [Fact] public void Unknown_template_is_never_hit() => Assert.False(HitOnce(TUnknown, S()));

    [Fact] public void Auto_smash_off_hits_nothing_trees_and_hives_included()
    {
        var s = S(x => { x.Smash = false; x.FellTrees = true; x.SmashHives = true; });
        _world.Add(TSmash, 2); _world.Add(TTree, 3); _world.Add(THive, 4);
        Run(s);
        Assert.Empty(_world.Hits);
    }

    [Fact] public void Auto_loot_off_F9_hits_nothing_trees_and_hives_included()
    {
        // F9 is the master switch: with auto loot off nothing is smashed, though "Smash things" stays on
        var s = S(x => { x.Looting = false; x.FellTrees = true; x.SmashHives = true; });
        _world.Add(TSmash, 2); _world.Add(TTree, 3); _world.Add(THive, 4); _world.Add(TStone, 5); _world.Add(TShared, 6);
        Run(s);
        Assert.Empty(_world.Hits);
        Assert.True(SmashSwitches.Of(s, new ServerLimits()).Off);
        // on again: smashing comes back with the same switches
        s.Looting = true;
        Run(s);
        Assert.NotEmpty(_world.Hits);
    }

    [Fact] public void Server_forbids_smashing() =>
        Assert.False(HitOnce(TSmash, S(), new ServerLimits { AllowSmash = false }));

    [Fact] public void Nothing_in_a_save_zone()
    {
        _world.SaveZone = true;
        Assert.False(HitOnce(TSmash, S()));
    }

    // ---- 0.2.15: the counter log says why nothing or a buildable prop was left (HadToRegister: a cellar's lying barrel
    // and bales stayed while the rest broke, and nothing in the log said why)

    private List<(Guid? Template, string Why)> Notes()
    {
        var notes = new List<(Guid?, string)>();
        _smash.Skipped = (_, template, why) => notes.Add((template, why));
        return notes;
    }

    [Fact] public void A_save_zone_is_noted_once_each_time_the_player_enters_it()
    {
        var notes = Notes();
        _world.Add(TSmash, 2);
        _world.SaveZone = true;
        Run(S());
        _now += 1000; Run(S());
        var (template, why) = Assert.Single(notes);
        Assert.Null(template);
        Assert.Contains("safe zone", why);
        _world.SaveZone = false;
        _now += 1000; Run(S());
        _world.SaveZone = true;
        _now += 1000; Run(S());
        Assert.Equal(2, notes.Count);
    }

    [Fact] public void A_buildable_prop_left_is_noted_once_per_template_and_reason()
    {
        var notes = Notes();
        _world.Add(TShared, 3);
        _world.Add(TShared, 4);
        _world.Add(TSmash, 5);
        Run(S(x => x.SmashBuildables = false));
        _now += 2000; Run(S(x => x.SmashBuildables = false));
        var (template, why) = Assert.Single(notes);
        Assert.Equal(TShared, template);
        Assert.Contains("Also buildable furniture", why);
        Assert.Equal(0, _world.BuildZoneCalls);   // the switch says it: the build zone is not asked for the note
        _world.BuildZone = true;
        _now += 2000; Run(S());
        Assert.Equal(2, notes.Count);
        Assert.Contains("near a base", notes[1].Why);
        _smash.Stop();
        _now += 2000; Run(S());
        Assert.Equal(3, notes.Count);   // a new world session notes it again
    }

    [Fact] public void World_props_are_hit_near_a_build_zone()
    {
        _world.BuildZone = true;
        Assert.True(HitOnce(TSmash, S()));
    }

    [Fact] public void Shared_only_away_from_build_zones()
    {
        Assert.True(HitOnce(TShared, S()));
        _world.Hits.Clear(); _world.Entities.Clear();
        _world.BuildZone = true;
        Assert.False(HitOnce(TShared, S()));
    }

    [Fact] public void Shared_off_when_buildable_smashing_is_off() =>
        Assert.False(HitOnce(TShared, S(x => x.SmashBuildables = false)));

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    public void Stones_need_both_collect_stones_and_ground_loot(bool stones, bool groundLoot, bool hit)
    {
        Assert.Equal(hit, HitOnce(TStone, S(x => { x.Stones = stones; x.GroundLoot = groundLoot; })));
    }

    [Fact] public void Shared_stones_need_both_switches_and_no_build_zone()
    {
        Assert.True(HitOnce(TStoneShared, S()));
        _world.Hits.Clear(); _world.Entities.Clear();
        Assert.False(HitOnce(TStoneShared, S(x => x.SmashBuildables = false)));
        _world.Hits.Clear(); _world.Entities.Clear();
        _world.BuildZone = true;
        Assert.False(HitOnce(TStoneShared, S()));
    }

    [Fact] public void Trees_only_with_smash_trees_and_away_from_build_zones()
    {
        Assert.False(HitOnce(TTree, S()));
        _world.Hits.Clear(); _world.Entities.Clear();
        Assert.True(HitOnce(TTree, S(x => x.FellTrees = true)));
        _world.Hits.Clear(); _world.Entities.Clear();
        Assert.False(HitOnce(TTree, S(x => x.FellTrees = true), new ServerLimits { AllowFelling = false }));
        _world.Hits.Clear(); _world.Entities.Clear();
        _world.BuildZone = true;
        Assert.False(HitOnce(TTree, S(x => x.FellTrees = true)));
    }

    [Fact] public void Hives_with_smash_beehives_are_hit_like_props_even_near_a_build_zone()
    {
        _world.BuildZone = true;
        Assert.True(HitOnce(THive, S(x => x.SmashHives = true)));
    }

    [Fact] public void Hives_with_only_smash_trees_fall_with_the_trees()
    {
        Assert.True(HitOnce(THive, S(x => x.FellTrees = true)));
        _world.Hits.Clear(); _world.Entities.Clear();
        _world.BuildZone = true;
        Assert.False(HitOnce(THive, S(x => x.FellTrees = true)));
    }

    [Fact] public void Hives_need_one_of_the_two_switches()
    {
        Assert.False(HitOnce(THive, S()));
        _world.Hits.Clear(); _world.Entities.Clear();
        Assert.False(HitOnce(THive, S(x => x.SmashHives = true), new ServerLimits { AllowHives = false }));
    }

    [Fact] public void Buildable_hives_with_smash_beehives_are_shared()
    {
        Assert.True(HitOnce(THiveShared, S(x => x.SmashHives = true)));
        _world.Hits.Clear(); _world.Entities.Clear();
        _world.BuildZone = true;
        Assert.False(HitOnce(THiveShared, S(x => x.SmashHives = true)));
    }

    [Fact] public void Radius_is_the_general_radius_capped_by_the_server()
    {
        var near = _world.Add(TSmash, 9);
        var far = _world.Add(TSmash, 14);
        Run(S(), new ServerLimits { MaxRadius = 10 });
        Assert.Contains(_world.Hits, h => h.Target == near);
        Assert.DoesNotContain(_world.Hits, h => h.Target == far);
    }

    [Fact] public void Outside_the_radius_is_not_hit()
    {
        _world.Add(TSmash, 16);
        Run(S());
        Assert.Empty(_world.Hits);
    }

    [Fact] public void At_most_four_per_step_nearest_first()
    {
        var ids = new[] { 9.0, 1, 7, 3, 5, 2 }.Select(x => (x, e: _world.Add(TSmash, x))).ToList();
        Run(S());
        Assert.Equal(4, _world.Hits.Count);
        var expected = ids.OrderBy(i => i.x).Take(4).Select(i => i.e).ToHashSet();
        Assert.True(expected.SetEquals(_world.Hits.Select(h => h.Target)));
        // the next second takes the rest
        _now += 1000;
        _world.Hits.Clear();
        Run(S());
        Assert.Equal(2, _world.Hits.Count);
    }

    [Fact] public void A_target_is_not_hit_again_while_it_breaks_and_given_up_after_three_tries()
    {
        var e = _world.Add(TSmash, 2);
        Run(S());
        _now += 1000; Run(S());                                   // 1 s later: still within RetryMs
        Assert.Single(_world.Hits);
        _now += 600; Run(S());                                    // 1.6 s after the first: again
        _now += 1600; Run(S());                                   // third try
        Assert.Equal(3, _world.Hits.Count);
        _now += 1600; Run(S());                                   // given up
        _now += 20_000; Run(S());
        Assert.Equal(3, _world.Hits.Count);
        _now += 10_000; Run(S());                                 // 30 s later it gets another round
        Assert.Equal(4, _world.Hits.Count);
        Assert.All(_world.Hits, h => Assert.Equal(e, h.Target));
    }

    [Fact] public void A_reused_entity_id_is_a_new_target()
    {
        var e = _world.Add(TSmash, 2, serial: 1);
        Run(S());
        _world.Despawn(e);
        _world.Entities.Add(new SmashTarget(e, TSmash, 2, new WorldPosition(2, 0, 0)));
        _now += 100; Run(S());
        Assert.Equal(2, _world.Hits.Count);
    }

    [Fact] public void The_candidate_list_is_shared_by_players_in_the_same_moment()
    {
        _world.Add(TSmash, 2);
        _smash.BeginStep(2);
        _smash.Run(Player, Origin, S(), new ServerLimits());
        _smash.Run(new EntityId(2), Origin, S(), new ServerLimits());
        Assert.Equal(1, _world.CandidateCalls);
        _now += global::KilnAutoLoot.Server.Smash.CandidateCacheMs;
        _smash.BeginStep(2);
        _smash.Run(Player, Origin, S(), new ServerLimits());
        Assert.Equal(2, _world.CandidateCalls);
    }

    [Fact] public void The_build_zone_is_asked_only_when_a_target_needs_it()
    {
        _world.Add(TSmash, 2);
        Run(S());
        Assert.Equal(0, _world.BuildZoneCalls);
        _world.Add(TShared, 3); _world.Add(TTree, 4);
        _now += 2000;
        Run(S(x => x.FellTrees = true));
        Assert.Equal(1, _world.BuildZoneCalls);
    }

    [Fact] public void Stop_forgets_the_tries()
    {
        _world.Add(TSmash, 2);
        Run(S());
        _smash.Stop();
        Run(S());
        Assert.Equal(2, _world.Hits.Count);
    }
    [Fact]
    public void The_first_prop_with_an_unknown_sight_answer_already_uses_the_height_fallback()
    {
        var below = _world.Add(TSmash, 2, y: -6);
        _world.SightOf[below] = Sight.Unknown;
        Run(S(s => s.HeightBelow = 4));
        Assert.Empty(_world.Hits);
    }

    // 0.2.22, HadToRegister's Necropolis report (2026-12-02): "Only what I can see" on, props behind a closed door and on
    // the floor below were hit. A look line of sight could not answer went to the height window, whose default is no
    // limit. Now such a target is left until a check answers; every fresh look is counted, and the first without an
    // answer is said once per world.
    [Fact]
    public void A_target_whose_sight_check_does_not_answer_is_not_hit_with_the_default_height_window()
    {
        var below = _world.Add(TSmash, 2, y: -6);
        var seen = _world.Add(TSmash, 3);
        _world.SightOf[below] = Sight.Unknown;
        var said = new List<string?>();
        _smash.FirstUnknown = said.Add;
        Run(S());                                   // the default height window: no limit
        Assert.Equal([seen], _world.Hits.Select(h => h.Target));
        Assert.Equal((1L, 0L, 1L, 0L), (_smash.Sights.Visible, _smash.Sights.Hidden, _smash.Sights.Unknown, _smash.Sights.Later));
        Assert.Equal([null], said);                 // the fake world gives no reason
        _now += 6000;                               // past the unanswered look's 5 s: asked again
        _world.SightOf[below] = Sight.Visible;
        Run(S());
        Assert.Contains(_world.Hits, h => h.Target == below);
        Assert.Single(said);                        // once per world
        Assert.Equal("smashSight=3/0/1/0", _smash.Sights.Text());
        _smash.Stop();
        Assert.Equal(0, _smash.Sights.Unknown);
    }

    [Fact]
    public void Without_a_line_of_sight_check_the_height_window_still_decides()
    {
        _world.SightOn = false;
        _world.Add(TSmash, 2, y: -6);
        Run(S());
        Assert.Single(_world.Hits);                 // 0 = no limit
        _now += 6000;
        Run(S(s => s.HeightBelow = 4));
        Assert.Single(_world.Hits);                 // 6 m below a window of 4 m
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_reused_game_entity_id_does_not_keep_a_cached_smash_classification(bool wasSmashable)
    {
        var id = _world.Add(wasSmashable ? TSmash : TUnknown, 2, serial: 0, y: -6);
        Run(S(s => { s.VisibleOnly = false; s.HeightBelow = 4; }));  // known, but not hit
        Assert.Empty(_world.Hits);
        _world.Entities[0] = new SmashTarget(id, wasSmashable ? TUnknown : TSmash, 0, new WorldPosition(2, 0, 0));
        _world.SpawnStamps[id]++;
        _now += 1000;
        Run(S());
        Assert.Equal(wasSmashable ? 0 : 1, _world.Hits.Count);
    }


    // ---- 0.2.24, IamSky009: with "Cut down trees" on, the skip list was ignored. The game hands a felled tree's yield
    // straight to whoever brought it down, so Logs, Twigs and Resin on the skip list still came. A tree is now judged as a
    // bush or crop: one skipped item in its yield leaves the whole tree.

    private static ItemFilter Filter(FilterMode mode = FilterMode.Skip, uint[]? skip = null, uint[]? only = null, uint focus = 0) =>
        new(mode, new IgnoreList("", ItemTable.Empty()).WithIds(skip ?? []),
            new IgnoreList("", ItemTable.Empty()).WithIds(only ?? []), focus);

    private static PersonalSettings Felling() => S(x => x.FellTrees = true);

    private void RunWith(ItemFilter filter, PersonalSettings? s = null)
    {
        _smash.BeginStep(1);
        _smash.Run(Player, Origin, s ?? Felling(), new ServerLimits(), filter);
    }

    [Fact]
    public void A_tree_whose_yield_holds_a_skipped_item_is_not_cut_down()
    {
        var notes = Notes();
        var tree = _world.Add(TTree, 2);
        RunWith(Filter(skip: [Resin]));   // one of its three items is enough, as for a bush
        Assert.DoesNotContain(_world.Hits, h => h.Target == tree);
        Assert.Equal(1, _smash.TreesLeft);
        var (template, why) = Assert.Single(notes);
        Assert.Equal(TTree, template);
        Assert.Contains($"gives {Resin} (on the skip list)", why);   // the item's name, its id without an item table
        Assert.Contains("not cut down", why);
    }

    [Fact]
    public void A_tree_that_gives_nothing_skipped_is_still_cut_down()
    {
        var oak = _world.Add(TTree, 2);
        var palm = _world.Add(TPalm, 3);
        RunWith(Filter(skip: [Logs, Twigs, Resin]));   // the player's list: the palm gives none of them
        Assert.Contains(_world.Hits, h => h.Target == palm);
        Assert.DoesNotContain(_world.Hits, h => h.Target == oak);
        _now += 1000;
        _world.Hits.Clear();
        RunWith(Filter());                               // nothing on the skip list: every tree comes down
        Assert.Contains(_world.Hits, h => h.Target == oak);
    }

    [Fact]
    public void A_tree_whose_yield_is_not_known_is_cut_down_in_skip_mode_as_an_unknown_harvest_is_taken()
    {
        var tree = _world.Add(TTreeUnknown, 2);
        RunWith(Filter(skip: [Logs]));
        Assert.Contains(_world.Hits, h => h.Target == tree);
        Assert.Equal(0, _smash.TreesLeft);
    }

    [Fact]
    public void Without_fell_trees_the_skip_list_changes_nothing_for_other_props()
    {
        var barrel = _world.Add(TSmash, 2);
        var tree = _world.Add(TTree, 3);
        RunWith(Filter(skip: [Logs]), S());   // fellTrees off: the tree was never a target
        Assert.Contains(_world.Hits, h => h.Target == barrel);
        Assert.DoesNotContain(_world.Hits, h => h.Target == tree);
        Assert.Equal(0, _smash.TreesLeft);
    }

    [Fact]
    public void Gather_focus_passes_over_the_skip_list_and_fells_only_trees_that_give_the_focus_item()
    {
        var notes = Notes();
        var oak = _world.Add(TTree, 2);
        var palm = _world.Add(TPalm, 3);
        var unknown = _world.Add(TTreeUnknown, 4);
        RunWith(Filter(skip: [Logs, Resin], focus: Logs));   // as a bush under focus: the skip list does not count
        Assert.Contains(_world.Hits, h => h.Target == oak);
        Assert.DoesNotContain(_world.Hits, h => h.Target == palm);
        Assert.DoesNotContain(_world.Hits, h => h.Target == unknown);   // a picking filter needs a known yield
        Assert.Equal(2, _smash.TreesLeft);
        Assert.Contains(notes, n => n.Template == TPalm && n.Why.Contains("gather focus"));
        Assert.Contains(notes, n => n.Template == TTreeUnknown && n.Why.Contains("not known"));
    }

    [Fact]
    public void Only_mode_fells_only_trees_that_give_something_on_the_only_list()
    {
        var notes = Notes();
        var oak = _world.Add(TTree, 2);
        var palm = _world.Add(TPalm, 3);
        var unknown = _world.Add(TTreeUnknown, 4);
        RunWith(Filter(FilterMode.Only, skip: [Twigs], only: [Resin]));   // the skip list does not count in Only mode
        Assert.Contains(_world.Hits, h => h.Target == oak);               // resin is on the only list: the whole tree
        Assert.DoesNotContain(_world.Hits, h => h.Target == palm);
        Assert.DoesNotContain(_world.Hits, h => h.Target == unknown);
        Assert.Contains(notes, n => n.Template == TPalm && n.Why.Contains("only list"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Repeated_tree_scans_do_not_build_disabled_or_duplicate_log_text(bool logEnabled)
    {
        for (var i = 0; i < 100; i++) _world.Add(TTree, 2);
        _smash.Skipped = logEnabled ? (_, _, _) => { } : null;
        var settings = Felling();
        var limits = new ServerLimits();

        long BytesPerPass(ItemFilter filter)
        {
            for (var i = 0; i < 16; i++)
            {
                _now += 1000;
                _smash.BeginStep(1);
                _smash.Run(Player, Origin, settings, limits, filter);
            }
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 10; i++)
            {
                _now += 1000;
                _smash.BeginStep(1);
                _smash.Run(Player, Origin, settings, limits, filter);
            }
            return (GC.GetAllocatedBytesForCurrentThread() - before) / 10;
        }

        // Both filters leave every tree. Only mode's diagnostic is a constant; skip mode needs an item name.
        // Their steady-state cost must match once logging is off or both reasons have already been logged.
        var onlyBytes = BytesPerPass(Filter(FilterMode.Only));
        var skipBytes = BytesPerPass(Filter(skip: [Logs]));
        Assert.True(skipBytes <= onlyBytes + 1024, $"skip {skipBytes} bytes/pass; only {onlyBytes} bytes/pass");
        Assert.Empty(_world.Hits);
    }

    [Fact]
    public void A_tree_left_by_the_filter_is_noted_once_but_counted_each_pass()
    {
        var notes = Notes();
        _world.Add(TTree, 2);
        _world.Add(TTree, 3);
        RunWith(Filter(skip: [Logs]));
        _now += 1000;
        RunWith(Filter(skip: [Logs]));
        Assert.Single(notes);               // once per player, template and reason, like the furniture notes
        Assert.Equal(4, _smash.TreesLeft);  // two trees, two passes
        Assert.Empty(_world.Hits);
        _smash.Stop();
        Assert.Equal(0, _smash.TreesLeft);
        RunWith(Filter(skip: [Logs]));
        Assert.Equal(2, notes.Count);        // a new world logs the reason again
        Assert.Equal(2, _smash.TreesLeft);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_resumed_pass_uses_the_new_filter_after_settings_change(bool initiallySkipped)
    {
        _world.InspectCostMicros = global::KilnAutoLoot.Server.Smash.RunBudgetMicros;
        _world.Add(TUnknown, 1);             // the first step ends before the tree is judged
        var tree = _world.Add(TTree, 2);
        RunWith(Filter(skip: initiallySkipped ? [Logs] : []));
        Assert.True(_smash.Pending(Player));
        var changed = Filter(skip: initiallySkipped ? [] : [Logs]);
        _now += 100;
        _smash.BeginStep(1);
        _smash.Resume(Player, Origin, Felling(), new ServerLimits(), changed);
        Assert.Equal(initiallySkipped, _world.Hits.Any(h => h.Target == tree));
        Assert.Equal(initiallySkipped ? 0 : 1, _smash.TreesLeft);
    }

    // ---- 0.2.25 (IamSky009's idea): "Trees with skipped items: Cut down". While it is in effect (LootServer passes
    // cutSkipped = PickupHold.Covers) what the filter leaves stays on the ground, so such a tree comes down.

    private void CutWith(ItemFilter filter, bool cutSkipped = true)
    {
        _smash.BeginStep(1);
        var s = Felling();
        s.TreesWithSkipped = SkippedTrees.CutDown;
        _smash.Run(Player, Origin, s, new ServerLimits(), filter, cutSkipped);
    }

    [Fact]
    public void Cut_down_fells_a_tree_whose_yield_holds_a_skipped_item()
    {
        var oak = _world.Add(TTree, 2);
        CutWith(Filter(skip: [Resin, Twigs]));   // the logs fly to the player, the resin and twigs stay on the ground
        Assert.Contains(_world.Hits, h => h.Target == oak && h.Kind == SmashKind.Tree);
        Assert.Equal(0, _smash.TreesLeft);
    }

    [Fact]
    public void Cut_down_still_leaves_a_tree_that_gives_only_skipped_items()
    {
        var notes = Notes();
        var oak = _world.Add(TTree, 2);
        var palm = _world.Add(TPalm, 3);
        CutWith(Filter(skip: [Logs, Twigs, Resin]));
        Assert.DoesNotContain(_world.Hits, h => h.Target == oak);   // it would give nothing: not felled for nothing
        Assert.Contains(_world.Hits, h => h.Target == palm);
        Assert.Equal(1, _smash.TreesLeft);
        var (template, why) = Assert.Single(notes);
        Assert.Equal(TTree, template);
        Assert.Contains("only what is on the skip list", why);
        Assert.Contains("not cut down", why);
    }

    [Fact]
    public void The_choice_without_the_hold_in_effect_is_0_2_24_unchanged()
    {
        // cut down chosen, but not in effect (a server that cannot keep walk-over pickups on the ground): the tree stays
        var notes = Notes();
        var oak = _world.Add(TTree, 2);
        CutWith(Filter(skip: [Resin]), cutSkipped: false);
        Assert.DoesNotContain(_world.Hits, h => h.Target == oak);
        Assert.Equal(1, _smash.TreesLeft);
        var (_, why) = Assert.Single(notes);
        Assert.Contains($"gives {Resin} (on the skip list)", why);
        Assert.Contains("Trees with skipped items", why);
        // and the default (no cutSkipped argument) is the same pass
        _now += 1000;
        _world.Hits.Clear();
        RunWith(Filter(skip: [Resin]));
        Assert.Empty(_world.Hits);
        Assert.Equal(2, _smash.TreesLeft);
    }

    [Fact]
    public void Cut_down_keeps_the_only_list_and_the_gather_focus_rule_for_trees()
    {
        var oak = _world.Add(TTree, 2);
        var palm = _world.Add(TPalm, 3);
        var unknown = _world.Add(TTreeUnknown, 4);
        CutWith(Filter(FilterMode.Only, only: [Resin]));
        Assert.Contains(_world.Hits, h => h.Target == oak);
        Assert.DoesNotContain(_world.Hits, h => h.Target == palm);
        Assert.DoesNotContain(_world.Hits, h => h.Target == unknown);
        _now += 1000;
        _world.Hits.Clear();
        CutWith(Filter(skip: [Logs], focus: PalmWood));
        Assert.Contains(_world.Hits, h => h.Target == palm);
        Assert.DoesNotContain(_world.Hits, h => h.Target == unknown);
    }

    [Fact]
    public void A_resumed_pass_keeps_cut_down()
    {
        _world.InspectCostMicros = global::KilnAutoLoot.Server.Smash.RunBudgetMicros;   // one look per step
        _world.Add(TUnknown, 1);
        var tree = _world.Add(TTree, 2);
        CutWith(Filter(skip: [Logs]));
        Assert.True(_smash.Pending(Player));
        var s = Felling();
        s.TreesWithSkipped = SkippedTrees.CutDown;
        for (var i = 0; i < 3 && _smash.Pending(Player); i++)
        {
            _smash.BeginStep(1);
            _smash.Resume(Player, Origin, s, new ServerLimits(), Filter(skip: [Logs]), cutSkipped: true);
        }
        Assert.Contains(_world.Hits, h => h.Target == tree);
        Assert.Equal(0, _smash.TreesLeft);
    }

    [Fact]
    public void A_pass_that_goes_on_in_the_next_step_keeps_the_filter()
    {
        _world.InspectCostMicros = global::KilnAutoLoot.Server.Smash.RunBudgetMicros;   // one look per step
        _world.Add(TUnknown, 1);
        var tree = _world.Add(TTree, 2);
        RunWith(Filter(skip: [Logs]));
        Assert.True(_smash.Pending(Player));
        for (var i = 0; i < 3 && _smash.Pending(Player); i++)
        {
            _smash.BeginStep(1);
            _smash.Resume(Player, Origin, Felling(), new ServerLimits(), Filter(skip: [Logs]));
        }
        Assert.DoesNotContain(_world.Hits, h => h.Target == tree);
        Assert.Equal(1, _smash.TreesLeft);
    }

    [Fact]
    public void Loot_skipped_in_base_fells_skipped_trees_inside_altar_bounds_only_and_keeps_only_mode()
    {
        var inBase = _world.Add(TTree, 2);
        var outside = _world.Add(TTree, 15);
        _world.AltarBases.Add((Origin, 10f, false));
        _world.BuildZone = false;

        var s = Felling();
        s.Radius = 25f;
        var skip = Filter(skip: [Logs]);

        _smash.Run(Player, Origin, s, new ServerLimits(), skip);
        Assert.DoesNotContain(_world.Hits, h => h.Target == inBase);
        Assert.DoesNotContain(_world.Hits, h => h.Target == outside);

        s.LootSkippedInBase = true;
        _now += 1000;
        _world.Hits.Clear();
        _smash.Run(Player, Origin, s, new ServerLimits(), skip);
        Assert.Contains(_world.Hits, h => h.Target == inBase);
        Assert.DoesNotContain(_world.Hits, h => h.Target == outside);

        _now += 1000;
        _world.Hits.Clear();
        var onlyOther = Filter(FilterMode.Only, skip: [Logs], only: [PalmWood]);
        _smash.Run(Player, Origin, s, new ServerLimits(), onlyOther);
        Assert.DoesNotContain(_world.Hits, h => h.Target == inBase);

        // Non-skipped trees and LootSkippedInBase=false must not query InAltarBase
        var palm = _world.Add(TPalm, 3);
        _world.Entities.RemoveAll(e => e.Entity == inBase || e.Entity == outside);
        _now += 1000;
        _world.InAltarBaseCalls = 0;
        _smash.Run(Player, Origin, s, new ServerLimits(), skip);
        Assert.Contains(_world.Hits, h => h.Target == palm);
        Assert.Equal(0, _world.InAltarBaseCalls);

        s.LootSkippedInBase = false;
        _world.Add(TTree, 2);
        _now += 1000;
        _world.InAltarBaseCalls = 0;
        _smash.Run(Player, Origin, s, new ServerLimits(), skip);
        Assert.Equal(0, _world.InAltarBaseCalls);
    }
}
