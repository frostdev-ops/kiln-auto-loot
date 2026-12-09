// SPDX-License-Identifier: MIT
// Smashing props, felling trees, smashing bee hives around each player once per second.
// LootServer starts a pass (Run) once per second per player on the tick thread, and calls Resume in the next server steps
// while that pass is not finished (Pending).
//
// C# picks the targets (the template's kind from Data.Smash, read from the game, the switches, the player's two states) and runs a
// one-target program per hit (SmashHit). Because the loop runs in C#:
//   - at most SmashRules.MaxTargetsPerStep (4) targets per player per pass and in any second (a pass that found its
//     targets late in its second does not let the next one add four more at once), nearest first;
//   - a pass looks at the targets nearest first and ends at the 4 nearest wanted ones or at the end of the list. In one
//     server step all players' passes together spend at most RunBudgetMicros and cast at most MaxRaysPerStep rays in at
//     most MaxRayMicrosPerStep (a quarter of the game's shared ray budget, Kiln.Queries: 64 rays and 500 us a step for
//     every mod and every creature's sight), and a pass stops for the step when either is spent or the game refuses a
//     ray (BudgetExceeded); then it goes on from there in the next step, until the next pass starts a second later.
//     LootServer.SmashStep lets the players take turns going first (BeginStep). Before 0.2.12 the rest waited for the
//     next second's pass, which began again at the nearest target: with more props out of sight near the player than
//     one step's rays cover (a cellar or the next room of a ruin, inside 15 m), every pass spent its rays on the same
//     nearest hidden ones, their answers ran out before the pass came back to them, and props in plain view behind them
//     were not looked at for a minute or more (HadToRegister, 2026-11-26; lab: tests/LabSmash Pace_cellar_below). A
//     pass looks at each target at most once, so a second costs at most one look at what is in reach;
//     each target's template is read once (Spawn.Inspect) and kept while it stays in reach;
//   - a target is hit again only after RetryMs (it needs a step or two to break), and after MaxTries hits that did
//     not break it, it is left alone for GiveUpMs (otherwise one target that never breaks would hold a slot forever);
//   - with "Only what I can see" on and line of sight there, only a target the player can see is hit (0.2.8); elsewhere
//     the height window decides (as for looting, LootLoop.SightDecides). A check looks at the prop itself
//     (BodySightHeight), then, when that is blocked or does not answer, at the point above it (AboveSightHeight, the
//     only one before 0.2.12: under a low ceiling it lay in the ceiling for a barrel on a stack or a shelf, which was
//     never smashed though in plain view; lab Pace_built_room). An answer is kept SightCacheMs, one blocked at both
//     points up to HiddenKeepMs while the player stays put. A check where neither point answers (a tile not loaded yet) leaves that
//     one target unhit for SightRetryMs, then it is asked again (0.2.22; until then the height window judged it, and
//     with its default of 0 = no limit that let anything through); before 0.2.12 one such answer turned
//     line of sight off for every target for 5 s, and props behind walls and under floors were smashed meanwhile
//     (lab: Pace_built_room, Pace_cellar_below).
//   - who placed a target decides before its template (0.2.17, PropOrigin, read once per target with its template): a
//     prop a player built is never smashed, and a buildable-looking one the world placed counts as plain (SmashRules).
//     A kept answer is read again right before the hit (at most 4 a pass): two entities from the save under one reused
//     id both have SpawnTime 0, so the kept answer may be the one before's (review of 0.2.17).
//     The first time furniture in reach is left for that reason (or, without kiln.build, because "Also buildable
//     furniture" is off) the player's game is told once per world session (Notice; it shows each notice once ever).
//   - a tree is judged by what it gives as well (0.2.24, SmashRules.TreeLeft): the game hands a felled tree's wood, resin
//     and twigs straight to whoever brought it down, past the skip list, so a tree that would give a skipped item stays
//     standing, as a bush or crop the skip list leaves (with the only list or gather focus: one that gives nothing they
//     take). Counted (TreesLeft) and noted once per player, template and reason like the furniture left.
//     0.2.25: with "Trees with skipped items: Cut down" in effect (cutSkipped, SmashRules.CutsSkippedTrees) the drops
//     the filter leaves stay on the ground (PickupHold refuses the walk-over pickup), so such a tree comes down for
//     anything else it gives; one that gives only what the filter leaves still stays.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;

namespace KilnAutoLoot.Server;

internal sealed class Smash
{
    public const long CandidateCacheMs = 250, RetryMs = 1500, GiveUpMs = 30_000;
    public const int MaxTries = 3;
    public const long RunBudgetMicros = 4_000;   // all passes' looks in one server step; a pass goes on in the next
    // Smashing's share of the game's ray budget in one server step, all players together: a quarter of the 64 rays and of
    // the 500 us that every mod's rays and every creature's sight share (Kiln.Queries), so a pass that goes on step after
    // step leaves the rest of every step to them (review of 0.2.12: a pass took every ray the game had left).
    public const int MaxRaysPerStep = 16;
    public const long MaxRayMicrosPerStep = 125;
    public const long KnownForgetMs = 2_500;     // a template kept for a target no Run saw this long is read again
    public const long SightCacheMs = 1_500;      // a line-of-sight answer per player and target is kept this long
    // ...and one blocked at both points up to HiddenKeepMs while the player stays within SightStillMetres of where it
    // was asked: a player standing in a ruin room is not asked about the cellar below every 1.5 s, so the pass gets on
    // to the props in view with smashing's share of the rays (review of 0.2.12). Keeping "hidden" longer only waits.
    public const long HiddenKeepMs = 5_000;
    public const double SightStillMetres = 1.0;
    public const long SightRetryMs = 5_000;      // a target's check did not answer: left this long, then asked again
    // Where a check looks, from the player's eye: the prop itself (0.6 m above its origin, the middle of a barrel or a
    // crate), then, only when that is blocked or does not answer, the point 1.5 m above it (all that was looked at
    // before 0.2.12). Both are in the target's own origin column, never moved sideways past a wall (as SightTrace's
    // corpse heights).
    public const double BodySightHeight = 0.6, AboveSightHeight = 1.5;

    /// <summary>What the last Run or Resume did in its server step (the "slow smash" line). <paramref name="Stopped"/>: the
    /// pass goes on in the next step (its time in this step is spent, or the game's ray budget).</summary>
    internal readonly record struct RunWork(int InReach, int Looked, int New, long InspectMicros, long SlowestInspect, bool Stopped);

    /// <summary>One player's pass: candidates scanned incrementally, in-reach hits sorted nearest first, how far it got,
    /// and what it hit. Kept per player across passes so nothing is allocated per 1 Hz run once warm.</summary>
    private sealed class Pass
    {
        public readonly List<EntityId> Candidates = [];
        public readonly List<EntityId> InReach = [];
        public readonly List<(double Dist, EntityId Id)> HitsBuf = [];
        public readonly List<(double Dist, SmashTarget Target, SmashKind Kind)> Wanted = [];
        public long StartedMs;
        public bool Active;
        public bool HasCandidates;
        public bool Scanning;
        public int ScanAt;
        public int Next;
        public int Hits;
        public bool Done => !Active || Hits >= SmashRules.MaxTargetsPerStep || (!Scanning && Next >= InReach.Count);

        public void Reset(long startedMs)
        {
            Active = true;
            HasCandidates = false;
            Scanning = true;
            Candidates.Clear();
            InReach.Clear();
            HitsBuf.Clear();
            Wanted.Clear();
            StartedMs = startedMs;
            ScanAt = 0;
            Next = 0;
            Hits = 0;
        }

        public void Deactivate()
        {
            Active = false;
            Candidates.Clear();
            HitsBuf.Clear();
            Wanted.Clear();
        }
    }

    private static readonly Comparison<(double Dist, EntityId Id)> CompareHitDist = (a, b) => a.Dist.CompareTo(b.Dist);
    private static readonly Comparison<(double Dist, SmashTarget Target, SmashKind Kind)> CompareWantedDist =
        (a, b) => a.Dist.CompareTo(b.Dist);

    // per player: the pass that is not finished yet
    private readonly Dictionary<uint, Pass> _passes = new();
    // per player: when their latest hits went out, oldest first (at most MaxTargetsPerStep in any second)
    private readonly Dictionary<uint, Queue<long>> _recentHits = new();
    // this server step (BeginStep): smashing's time, rays and ray time, every player's pass together; whose turn it is
    private long _stepMicros, _stepRayMicros;
    private int _stepRays, _turn;

    internal RunWork LastRun { get; private set; }

    /// <summary>What smashing's line-of-sight looks answered since the world started (a look is one or two rays; kept
    /// answers are not counted again). 0.2.22: smashing counted none, so a report could not say how often line of sight
    /// did not decide.</summary>
    internal struct SightTally
    {
        public long Visible, Hidden, Unknown, Later;

        public readonly string Text() => $"smashSight={Visible}/{Hidden}/{Unknown}/{Later}";
    }

    internal SightTally Sights;

    /// <summary>Trees the player's item filter left standing since the world started, one per look (0.2.24; counted as
    /// the loot loop counts a bush its yield leaves): the counter log's smashTreesLeft=.</summary>
    internal long TreesLeft;

    /// <summary>The first look of a world that line of sight could not answer (the check's reason, null when not
    /// known): LootServer's kiln.log line, once per world.</summary>
    public Action<string?>? FirstUnknown { get; set; }
    private bool _unknownSaid;

    private readonly Func<long> _micros;
    // per target: its template and serial from its first Spawn.Inspect, when a Run last saw it, and who placed it (read
    // once, the first time its template is a smash target; null until then)
    private readonly Dictionary<uint, (Guid Template, ulong Serial, long Stamp, long SeenMs, PropOrigin? Origin)> _known = new();
    // per player and target: what line of sight said, until when, and when and from where it was asked
    private readonly Dictionary<(uint Player, uint Target),
        (long Until, ulong Serial, long Stamp, Sight Answer, long AskedMs, WorldPosition From)> _sight = new();
    private long _lastKnownPrune;

    private readonly ISmashWorld _world;
    private readonly Func<long> _nowMs;
    private SmashTable? _table;
    private readonly Func<SmashTable> _loadTable;

    // the Destructible list of the last few hundred ms, shared by every player's Run
    private IReadOnlyList<EntityId> _candidates = [];
    private long? _candidatesAt;
    // per target (a world entity, shared by all players): hits sent and when
    private readonly Dictionary<uint, Tries> _tries = new();
    private long _lastPrune;

    private sealed class Tries
    {
        public ulong Serial;
        public long Stamp;
        public int Count;
        public long LastMs;
        public long IgnoreUntilMs;
    }

    public Smash(Data data, ISmashWorld? world = null) : this(data, world ?? new KilnSmashWorld(), () => Environment.TickCount64, () => data.Smash) { }

    internal Smash(Data data, ISmashWorld world, Func<long> nowMs, Func<SmashTable> table, Func<long>? micros = null)
    {
        _micros = micros ?? LootLoop.StopwatchMicros;
        Data = data;
        _world = world;
        _nowMs = nowMs;
        _loadTable = table;
    }

    public Data Data { get; }

    internal SmashTable Table => _table ??= _loadTable();

    /// <summary>Told after each hit (the debug log while counterLog is on): the target, its kind and the switches used.</summary>
    public Action<SmashTarget, SmashKind, SmashSwitches>? Hit { get; set; }

    /// <summary>Told why nothing or a prop is left (the debug log while counterLog is on): the player, the template (null:
    /// the whole pass) and the reason. Once each time a player enters a save zone, and once per player, template and
    /// reason in a world session for furniture players can build that the switch or a nearby base leaves standing, and for
    /// a tree the item filter leaves (0.2.24).</summary>
    public Action<EntityId, Guid?, string>? Skipped { get; set; }

    public const string InSaveZoneNote = "in a base (a Flame Altar's safe zone): nothing is smashed while you stand there";
    public const string BuildablesOffNote = "furniture players can build: left while 'Also buildable furniture' is off";
    public const string NearBaseNote = "furniture players can build: left while you are near a base (your build cursor is in a build zone)";
    public const string PlacedNote = "a player built it: never smashed";
    public const string UnsureNote = "furniture players can build: left because who placed it could not be read (kiln.build had no answer)";
    private const int MaxNotes = 4096;
    private readonly HashSet<uint> _inSaveZone = new();
    private readonly HashSet<(uint Player, Guid Template, string Why)> _noted = new();
    private readonly HashSet<(uint Player, Guid Template, ItemRefusal Why, uint Item, bool Unknown, bool CutDown)> _treesNoted = new();

    /// <summary>Told the first time in a world session that furniture in a player's reach is left for a reason the
    /// player may wonder about (SmashNotice): LootServer sends it to the player's game, which shows each one once ever.
    /// Not tied to the counter log.</summary>
    public Action<EntityId, SmashNotice>? Notice { get; set; }
    private readonly HashSet<(uint Player, SmashNotice Notice)> _told = new();

    /// <summary>At ServerStartedEvent (per hosted world).</summary>
    public void Start()
    {
        var t = Table;
        SmashHit.Reset();
        KilnLog.Info($"kiln-auto-loot: smash: {t.Count} templates (smash {t.CountOf(SmashKind.Smash)}, shared {t.CountOf(SmashKind.Shared)}, " +
                     $"stones {t.CountOf(SmashKind.Stone) + t.CountOf(SmashKind.StoneShared)}, trees {t.CountOf(SmashKind.Tree)}, " +
                     $"hives {t.CountOf(SmashKind.Beehive) + t.CountOf(SmashKind.BeehiveShared)})");
        KilnLog.Info(Capabilities.Is("kiln.build") && Capabilities.Is("kiln.world")
            ? "kiln-auto-loot: smash: who placed a prop is read (kiln.build): what players built is never smashed, the world's buildable-looking props count as plain"
            : "kiln-auto-loot: smash: who placed a prop cannot be read here (no kiln.build): 'Also buildable furniture' decides, as before 0.2.17");
    }

    /// <summary>At ServerStoppingEvent: drop every per-world state.</summary>
    public void Stop()
    {
        _candidates = [];
        _candidatesAt = null;
        _passes.Clear();
        _recentHits.Clear();
        BeginStep(0);
        _tries.Clear();
        _known.Clear();
        _sight.Clear();
        _inSaveZone.Clear();
        _noted.Clear();
        _treesNoted.Clear();
        _told.Clear();
        Sights = default;
        TreesLeft = 0;
        _unknownSaid = false;
        LastRun = default;
        _lastKnownPrune = 0;
        _lastPrune = 0;
    }

    /// <summary>Once per second per player, tick thread: starts a new pass (an unfinished one of this player is dropped).
    /// Does nothing when auto loot (s.Looting, F9) or s.Smash is off or the limits forbid it. Only targets the player can
    /// see are hit where line of sight decides, else only those inside the height window (heightAbove / heightBelow).
    /// <paramref name="filter"/>: the player's skip list, only list and gather focus (PlayerLoot.Filter); a tree that
    /// would give what it leaves stays standing (SmashRules.TreeLeft). Null: no tree is left for its yield.
    /// <paramref name="cutSkipped"/>: "Trees with skipped items: Cut down" is in effect for the player (0.2.25,
    /// SmashRules.CutsSkippedTrees): a tree comes down for anything it gives that the filter takes.</summary>
    public void Run(EntityId player, WorldPosition position, PersonalSettings s, ServerLimits limits, ItemFilter? filter = null,
        bool cutSkipped = false)
    {
        var sw = SmashSwitches.Of(s, limits);
        if (sw.Off)
        {
            if (_passes.TryGetValue(player.Value, out var inactive)) inactive.Deactivate();
            LastRun = default;
            return;                                       // smashing off or no radius: nothing found
        }
        if (_world.InSaveZone(player))                            // nothing at all in a save zone
        {
            if (_passes.TryGetValue(player.Value, out var inactive)) inactive.Deactivate();
            LastRun = default;
            if (_inSaveZone.Add(player.Value)) Skipped?.Invoke(player, null, InSaveZoneNote);
            return;
        }
        _inSaveZone.Remove(player.Value);

        var now = _nowMs();
        var table = Table;
        if (table.Count == 0)
        {
            if (_passes.TryGetValue(player.Value, out var inactive)) inactive.Deactivate();
            LastRun = default;
            return;
        }
        PruneTries(now);
        if (!_passes.TryGetValue(player.Value, out var pass)) _passes[player.Value] = pass = new Pass();
        pass.Reset(now);
        Slice(player, position, pass, s, sw, table, now, filter, cutSkipped);
        if (pass.Done) pass.Deactivate();
    }

    /// <summary>A prop a player built (any kind), or a buildable prop the switch or a nearby base leaves: the counter log
    /// is told once per player, template and reason (Skipped), the player's game once per world session and notice
    /// (Notice): a player's piece left away from any base (PlayerBuilt), furniture left away from any base because "Also
    /// buildable furniture" is off where the server cannot tell who placed it (BuildablesOff). <paramref name="near"/> is
    /// what the pass already asked (null: not asked); queried via <see cref="IsNearBuildZone"/> when needed.</summary>
    private void NoteLeft(EntityId player, Guid template, SmashKind kind, in SmashSwitches sw, PropOrigin origin, ref bool? near)
    {
        if (origin == PropOrigin.Placed)
        {
            Note(player, template, PlacedNote);
            // near a base a player's furniture staying is no news (0.2.16 left it there too)
            if (Notice is not null && !_told.Contains((player.Value, SmashNotice.PlayerBuilt)) && !IsNearBuildZone(player, ref near))
                Tell(player, SmashNotice.PlayerBuilt);
            return;
        }
        if (kind is not (SmashKind.Shared or SmashKind.StoneShared)) return;
        if (kind == SmashKind.StoneShared && !sw.Stones) return;   // the stones switch leaves it: not about furniture
        if (origin == PropOrigin.Unsure)
        {
            Note(player, template, UnsureNote);
            return;
        }
        if (origin == PropOrigin.World || sw.Buildables)
        {
            if (near == true) Note(player, template, NearBaseNote);   // the only reason left for these
            return;
        }
        Note(player, template, BuildablesOffNote);
        // near a base the switch would not smash it either: the note's "to smash it too, turn it on" waits until it would
        if (Notice is not null && !_told.Contains((player.Value, SmashNotice.BuildablesOff)) && !IsNearBuildZone(player, ref near))
            Tell(player, SmashNotice.BuildablesOff);
    }

    private bool IsNearBuildZone(EntityId player, ref bool? near) => near ??= _world.NearBuildZone(player);

    /// <summary>Why the item filter leaves a tree (SmashRules.TreeLeft), for the counter log's "smash: ... left" line.
    /// <paramref name="cutDown"/>: "Trees with skipped items: Cut down" was in effect (0.2.25).</summary>
    private string TreeLeftNote(ItemRefusal refusal, uint item, bool yieldUnknown, bool cutDown) => refusal switch
    {
        ItemRefusal.Skipped when cutDown =>
            $"a tree that gives only what is on the skip list ({ItemName(item)} and the rest): not cut down, as it would give you nothing",
        ItemRefusal.Skipped => $"a tree that gives {ItemName(item)} (on the skip list): not cut down, as a felled tree's yield flies to you " +
                               "(see \"Trees with skipped items\")",
        ItemRefusal.NotFocus => yieldUnknown
            ? "a tree whose yield is not known: not cut down while the gather focus is on"
            : "a tree that gives nothing the gather focus takes: not cut down",
        _ => yieldUnknown
            ? "a tree whose yield is not known: not cut down with the only list"
            : "a tree that gives nothing on the only list: not cut down",
    };

    private string ItemName(uint item) =>
        Data?.Items is { } items && items.TryGet(item, out var row) && (row.English.Length > 0 ? row.English : row.Internal) is { Length: > 0 } name
            ? name
            : item.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void Note(EntityId player, Guid template, string why)
    {
        if (Skipped is null || _noted.Count + _treesNoted.Count >= MaxNotes || !_noted.Add((player.Value, template, why))) return;
        Skipped(player, template, why);
    }

    private void NoteTreeLeft(EntityId player, Guid template, ItemRefusal refusal, uint item, bool yieldUnknown, bool cutDown)
    {
        // Check the logging switch and a value-only key before building the item name and message.
        if (Skipped is null || _noted.Count + _treesNoted.Count >= MaxNotes ||
            !_treesNoted.Add((player.Value, template, refusal, item, yieldUnknown, cutDown))) return;
        Skipped(player, template, TreeLeftNote(refusal, item, yieldUnknown, cutDown));
    }

    private void Tell(EntityId player, SmashNotice notice)
    {
        if (_told.Count < MaxNotes && _told.Add((player.Value, notice))) Notice?.Invoke(player, notice);
    }

    /// <summary>At the start of every server step, before any player's Run or Resume (LootServer.SmashStep): the step's
    /// smash time and rays start from nothing. Returns the index of the player (of <paramref name="players"/>) who goes
    /// first in this step: they take turns, so one player's pass that wants every ray never leaves another without.</summary>
    public int BeginStep(int players)
    {
        _stepMicros = _stepRayMicros = 0;
        _stepRays = 0;
        if (players <= 0) return _turn = 0;
        return _turn = (_turn + 1) % players;
    }

    /// <summary>The player has a pass that goes on in the next server step (call <see cref="Resume"/> then).</summary>
    public bool Pending(EntityId player) => _passes.TryGetValue(player.Value, out var pass) && !pass.Done;

    /// <summary>The next server step of the player's unfinished pass, tick thread; the switches, the limits and the save
    /// zone are checked again, the radius and the height window from <paramref name="position"/> (where the player is
    /// now), and a pass a second old gives way to the next one.</summary>
    public void Resume(EntityId player, WorldPosition position, PersonalSettings s, ServerLimits limits, ItemFilter? filter = null,
        bool cutSkipped = false)
    {
        if (!_passes.TryGetValue(player.Value, out var pass) || !pass.Active) return;
        var now = _nowMs();
        var sw = SmashSwitches.Of(s, limits);
        if (sw.Off || now - pass.StartedMs >= 1000 || Table.Count == 0 || _world.InSaveZone(player))
        {
            pass.Deactivate();
            LastRun = default;
            return;
        }
        Slice(player, position, pass, s, sw, Table, now, filter, cutSkipped);
        if (pass.Done) pass.Deactivate();
    }

    private static void CopyCandidates(IReadOnlyList<EntityId> src, List<EntityId> dst)
    {
        dst.Clear();
        if (dst.Capacity < src.Count) dst.Capacity = src.Count + Math.Max(256, src.Count / 4);
        if (src is ICollection<EntityId> col) dst.AddRange(col);
        else for (var i = 0; i < src.Count; i++) dst.Add(src[i]);
    }

    /// <summary>One server step of a pass: scans candidates into a sorted local list and works through them nearest
    /// first, spending at most <see cref="RunBudgetMicros"/> per server step across candidate filtering and target
    /// inspection.</summary>
    private void Slice(EntityId player, WorldPosition position, Pass pass, PersonalSettings s, SmashSwitches sw, SmashTable table, long now,
        ItemFilter? filter, bool cutSkipped)
    {
        var started = _micros();
        var budgetUsed = _stepMicros > 0;
        if (pass.Scanning)
        {
            if (!pass.HasCandidates)
            {
                if (_candidatesAt is not { } cat || now - cat >= CandidateCacheMs)
                {
                    _candidates = _world.Candidates();
                    _candidatesAt = now;
                }
                // Snapshot into the pass's own buffer: KilnSmashWorld.Candidates() reuses one List on its next call.
                CopyCandidates(_candidates, pass.Candidates);
                pass.HasCandidates = true;
                if (pass.Candidates.Count > 0)
                {
                    budgetUsed = true;
                    if (_stepMicros + (_micros() - started) >= RunBudgetMicros)
                    {
                        LastRun = new RunWork(0, 0, 0, 0, 0, true);
                        _stepMicros += _micros() - started;
                        return;
                    }
                }
            }
            var candidates = pass.Candidates;
            var radius = (double)sw.Radius;
            var rp = radius + 1e-6;
            var radiusSq = rp * rp;
            var scanned = 0;
            while (pass.ScanAt < candidates.Count)
            {
                if (scanned > 0 && _stepMicros + (_micros() - started) >= RunBudgetMicros)
                {
                    LastRun = new RunWork(0, 0, 0, 0, 0, true);
                    _stepMicros += _micros() - started;
                    return;
                }
                var e = candidates[pass.ScanAt++];
                scanned++;
                budgetUsed = true;
                if (!_world.TryGetPosition(e, out var p)) continue;
                double dx = p.X - position.X, dy = p.Y - position.Y, dz = p.Z - position.Z;
                var d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > radiusSq) continue;
                var d = Math.Sqrt(d2);
                if (d <= radius) pass.HitsBuf.Add((d, e));
            }
            if (pass.HitsBuf.Count > 1) pass.HitsBuf.Sort(CompareHitDist);
            for (var i = 0; i < pass.HitsBuf.Count; i++) pass.InReach.Add(pass.HitsBuf[i].Id);
            pass.HitsBuf.Clear();
            pass.Candidates.Clear();
            pass.Scanning = false;
        }

        bool? near = null;
        var sightDecides = s.VisibleOnly && _world.SightAvailable;

        var wanted = pass.Wanted;
        wanted.Clear();
        var inReach = pass.InReach;
        int looked = 0, fresh = 0;
        long inspectMicros = 0, slowest = 0;
        var stopped = false;
        // the pass's own 4, and no more than 4 in the last second (the previous pass may have hit late in its second)
        var room = Math.Min(SmashRules.MaxTargetsPerStep - pass.Hits, HitsLeft(player, now));
        for (; pass.Next < inReach.Count; pass.Next++)
        {
            var e = inReach[pass.Next];
            if (wanted.Count >= room) break;   // the nearest wanted ones are found, or this second's hits are
            if ((looked > 0 || budgetUsed) && _stepMicros + (_micros() - started) >= RunBudgetMicros)
            {
                stopped = true;   // the rest goes on in the next server step
                break;
            }
            looked++;
            SmashTarget? found;
            PropOrigin? origin = null;
            var originKept = false;
            if (_known.TryGetValue(e.Value, out var k) && k.Stamp == _world.SpawnStamp(e))
            {
                found = _world.TryGetPosition(e, out var here) ? new SmashTarget(e, k.Template, k.Serial, here, k.Stamp) : null;
                if (found is null) _known.Remove(e.Value);
                else _known[e.Value] = (k.Template, k.Serial, k.Stamp, now, k.Origin);
                origin = k.Origin;
                originKept = origin is not null;
            }
            else
            {
                var t0 = _micros();
                found = _world.Inspect(e);
                var took = _micros() - t0;
                fresh++;
                inspectMicros += took;
                if (took > slowest) slowest = took;
                if (found is { } f) _known[e.Value] = (f.Template, f.Serial, f.Stamp, now, null);
            }
            if (found is not { } target || !table.TryGet(target.Template, out var kind))
            {
                ProbeTrace.Note(e, "smash: not a smash target");
                continue;
            }
            if (origin is null)
            {
                // who placed it: read once, only for smash targets, and kept with the template while it stays in reach
                var t0 = _micros();
                origin = _world.Origin(e);
                inspectMicros += _micros() - t0;
                if (_known.TryGetValue(e.Value, out var kk)) _known[e.Value] = kk with { Origin = origin };
            }
            var from = origin.Value;
            if (!sightDecides && !HeightWindow.Allows(target.Position.Y - position.Y, s))
            {
                ProbeTrace.Note(e, $"smash: {kind}, outside the height window");
                continue;   // the player's height window
            }
            if (!SmashRules.Wants(kind, sw, from, _world, player, ref near))
            {
                NoteLeft(player, target.Template, kind, sw, from, ref near);
                continue;
            }
            if (kind == SmashKind.Tree)
            {
                var yield = table.TreeYield(target.Template);
                var ignoreSkip = s.LootSkippedInBase && filter is { Picks: false } && filter.Skip.Ids.Count > 0 && _world.InAltarBase(target.Position);
                var refusal = SmashRules.TreeLeft(yield, filter, out var skipped, cutSkipped, ignoreSkip);
                if (refusal != ItemRefusal.None)
                {
                    TreesLeft++;
                    ProbeTrace.Note(e, $"smash: tree left by the item filter ({refusal}{(skipped != 0 ? $", item {skipped}" : "")})");
                    NoteTreeLeft(player, target.Template, refusal, skipped, yield.Count == 0, cutSkipped && !filter!.Picks);
                    continue;
                }
            }
            if (!MayHit(target, now)) continue;
            // out of reach now (a pass that goes on after the player moved, or the radius was lowered): no ray for it
            var dist = target.Position.DistanceTo(position);
            if (dist > sw.Radius) continue;
            if (sightDecides)
            {
                var seen = Look(player, target, position, now);
                if (seen == Sight.Later)
                {
                    stopped = true;   // this step's rays are spent (ours or the game's): ask this one again in the next step
                    break;
                }
                if (seen == Sight.Hidden)
                {
                    ProbeTrace.Note(e, $"smash: {kind}, not in plain view");
                    continue;
                }
                // this one's check did not answer: left until one does (0.2.22; before, the height window judged it, and
                // with its default of 0 = no limit props behind a closed door or on the floor below were hit)
                if (seen == Sight.Unknown)
                {
                    ProbeTrace.Note(e, "smash: sight did not answer, left (Only what I can see)");
                    continue;
                }
            }
            if (originKept && from != PropOrigin.Unknown)
            {
                // who placed it, read again right before the hit (at most 4 a pass): a kept answer may be another
                // entity's. The SpawnTime check tells a reused id apart only when one of the two was spawned in this
                // session; two that both came from the save (SpawnTime 0) look alike, and a player's piece must never be
                // hit on the answer kept for a world prop (owner 2026-11-30)
                var t0 = _micros();
                var again = _world.Origin(e);
                inspectMicros += _micros() - t0;
                if (again != from)
                {
                    _known.Remove(e.Value);   // another entity: its template and origin are read anew in the next pass
                    ProbeTrace.Note(e, $"smash: placed by {again} now (kept: {from}), read anew in the next pass");
                    continue;
                }
            }
            wanted.Add((dist, target, kind));
        }
        LastRun = new RunWork(inReach.Count, looked, fresh, inspectMicros, slowest, stopped);
        if (wanted.Count > 1) wanted.Sort(CompareWantedDist);
        for (var i = 0; i < wanted.Count; i++)
        {
            var (_, target, kind) = wanted[i];
            pass.Hits++;
            if (!_recentHits.TryGetValue(player.Value, out var recent)) _recentHits[player.Value] = recent = new();
            recent.Enqueue(now);
            Remember(target, now);
            _known.Remove(target.Entity.Value);   // a hit target breaks and its id may come back as another: read it anew
            ProbeTrace.Note(target.Entity, $"smash: hit as {kind}");
            _world.Hit(player, target, kind);
            Hit?.Invoke(target, kind, sw);
        }
        wanted.Clear();
        _stepMicros += _micros() - started;
    }

    public void PlayerLeft(EntityId player)
    {
        _passes.Remove(player.Value);   // the tries belong to the targets
        _recentHits.Remove(player.Value);
    }

    /// <summary>The player left the world (Players.Left; <see cref="PlayerLeft"/> also runs while one is dead or loading):
    /// the notices told to this id go too, as the game hands it to the next player who joins (whose game shows each
    /// notice once ever).</summary>
    public void PlayerGone(EntityId player)
    {
        PlayerLeft(player);
        _told.RemoveWhere(t => t.Player == player.Value);
    }

    /// <summary>How many more hits the player may have in this second (SmashRules.MaxTargetsPerStep in any second).</summary>
    private int HitsLeft(EntityId player, long now)
    {
        if (!_recentHits.TryGetValue(player.Value, out var recent)) return SmashRules.MaxTargetsPerStep;
        while (recent.Count > 0 && now - recent.Peek() >= 1000) recent.Dequeue();
        return SmashRules.MaxTargetsPerStep - recent.Count;
    }

    /// <summary>Line of sight from the player to the target, at the prop itself and, when that is blocked or does not
    /// answer, at the point above it. Visible: either is clear, kept <see cref="SightCacheMs"/>. Hidden: one is blocked
    /// and the other is not clear, kept <see cref="SightCacheMs"/>, and when both are blocked up to
    /// <see cref="HiddenKeepMs"/> while the player stays within <see cref="SightStillMetres"/> of where it was asked. Unknown: neither answered, the target is
    /// left (0.2.22; the height window judged it before), kept <see cref="SightRetryMs"/> (after <see cref="SightCacheMs"/> only while the
    /// player stays put); before the review a body check that did not answer went to the height window without asking
    /// the point above, which 0.2.11 would have found blocked. Later: this server step's rays are spent (smashing's
    /// share, <see cref="MaxRaysPerStep"/> and <see cref="MaxRayMicrosPerStep"/>, or the game's budget), nothing is
    /// kept (both are asked again in the next step).</summary>
    private Sight Look(EntityId player, in SmashTarget t, WorldPosition position, long now)
    {
        var key = (player.Value, t.Entity.Value);
        if (_sight.TryGetValue(key, out var c) && c.Until > now && c.Serial == t.Serial && c.Stamp == t.Stamp &&
            (now - c.AskedMs < SightCacheMs || c.From.DistanceTo(position) <= SightStillMetres)) return c.Answer;
        // a look takes up to two rays: with fewer left of smashing's share in this step it waits for the next
        if (_stepRays + 2 > MaxRaysPerStep || _stepRayMicros >= MaxRayMicrosPerStep) return Sight.Later;
        var body = Ray(player, t.Entity, BodySightHeight);
        var answer = body;
        var blockedTwice = false;
        if (body is Sight.Hidden or Sight.Unknown)
        {
            var above = Ray(player, t.Entity, AboveSightHeight);
            blockedTwice = body == Sight.Hidden && above == Sight.Hidden;
            answer = above switch
            {
                Sight.Visible => Sight.Visible,
                Sight.Hidden => Sight.Hidden,   // a known blockage there stands, whatever the body's ray said
                Sight.Later => Sight.Later,
                _ => body,                      // the second did not answer: the body's Hidden stands, or neither answered
            };
        }
        if (answer == Sight.Later)
        {
            Sights.Later++;
            return answer;   // the pass asks again in the next step
        }
        switch (answer)
        {
            case Sight.Visible: Sights.Visible++; break;
            case Sight.Hidden: Sights.Hidden++; break;
            default:
                Sights.Unknown++;
                if (!_unknownSaid)
                {
                    _unknownSaid = true;
                    FirstUnknown?.Invoke(_world.LastSightRefusal);
                }
                break;
        }
        // only a prop blocked at both points is kept the longer while the player stands still; hidden on one answer
        // (the other did not answer yet) it is asked again as soon as any answer is
        var keep = answer switch
        {
            Sight.Unknown => SightRetryMs,
            Sight.Hidden when blockedTwice => HiddenKeepMs,
            _ => SightCacheMs,
        };
        _sight[key] = (now + keep, t.Serial, t.Stamp, answer, now, position);
        return answer;
    }

    /// <summary>One line-of-sight ray, counted against smashing's share of the step (a BudgetExceeded refusal casts
    /// nothing; its time still counts).</summary>
    private Sight Ray(EntityId player, EntityId target, double height)
    {
        var t0 = _micros();
        var answer = _world.LineOfSight(player, target, height);
        _stepRayMicros += _micros() - t0;
        if (answer != Sight.Later) _stepRays++;
        return answer;
    }

    private bool MayHit(in SmashTarget t, long now)
    {
        if (!_tries.TryGetValue(t.Entity.Value, out var tr) || tr.Serial != t.Serial || tr.Stamp != t.Stamp) return true;
        if (now < tr.IgnoreUntilMs) return false;
        return now - tr.LastMs >= RetryMs;
    }

    private void Remember(in SmashTarget t, long now)
    {
        if (!_tries.TryGetValue(t.Entity.Value, out var tr) || tr.Serial != t.Serial || tr.Stamp != t.Stamp)
            _tries[t.Entity.Value] = tr = new Tries { Serial = t.Serial, Stamp = t.Stamp };
        if (tr.IgnoreUntilMs != 0 && now >= tr.IgnoreUntilMs) { tr.Count = 0; tr.IgnoreUntilMs = 0; }
        tr.Count++;
        tr.LastMs = now;
        if (tr.Count >= MaxTries) tr.IgnoreUntilMs = now + GiveUpMs;
    }

    private void PruneTries(long now)
    {
        if (now - _lastKnownPrune >= 1000)
        {
            _lastKnownPrune = now;
            foreach (var (id, k) in _known)
                if (now - k.SeenMs > KnownForgetMs) _known.Remove(id);
            foreach (var (key, c) in _sight)
                if (c.Until <= now) _sight.Remove(key);
        }
        if (now - _lastPrune < 10_000) return;
        _lastPrune = now;
        foreach (var (id, tr) in _tries)
            if (now - tr.LastMs > GiveUpMs * 2 && now >= tr.IgnoreUntilMs) _tries.Remove(id);
    }
}
