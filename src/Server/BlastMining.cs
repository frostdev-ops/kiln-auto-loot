// SPDX-License-Identifier: MIT
// 0.2.27 (Pawz's request): "Blast mining": what a player's bomb or explosive arrow breaks gives its materials, as the
// player's pickaxe does (Core/BlastRules says how the game digs and where the numbers come from).
//
// Kiln 0.2.0-dev.29's attachments (Abilities.Natives.Attach) put handlers before two of the game's natives without
// changing its programs:
//  - spawnEntity in the bomb and explosive-arrow explosions (BlastCatalog.Spawners): when the explosion belongs to a
//    player with blast mining in effect (its impact root, NativeContext.Root) and spawns one of their blast terraform
//    templates, the spawn point is noted with the player (BlastSpawns), since a bomb's terraform entity is its own root;
//  - terraforming in the blast terraform programs (BlastCatalog.Programs): a dig without a root argument at a noted point
//    is read (point, radius, damage per hardness), kept from running (Cancel) and queued.
// The next server step's Pre reads the cells around the dig and spawns the same terraform template at that point with the
// game's hierarchy for it (Kiln's RunImpact: the player as its permission check, and as its root for an arrow's; the very
// dig the game's blast makes, so the same cells break, wherever and for whomever the game's blasts break them); its
// terraforming call is recognised by its point and let through, and a step after it ran the cells are read
// again: the player gets each terrain material's item for the matter it lost, at the game's own cells per item.
// Everything else stays the game's: other players' and enemies' blasts, barrels, meteors, digs that add, a call whose
// arguments do not read as expected, a full queue, and any world where the attachments, the ECS bridge (the root) or
// the material catalog are missing.
// The handlers run on the thread that runs the game's Impact programs: no Kiln tick-thread API there, no allocation
// besides the queue's, never a throw (a fault leaves the call to the game).
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

/// <summary>What blast mining needs of the world (tick thread). <see cref="KilnBlastWorld"/> in the game; tests pass
/// their own.</summary>
internal interface IBlastWorld
{
    /// <summary>The cells around a dig (radius in metres).</summary>
    CellBox BoxAround(WorldPosition at, double half);
    /// <summary>The cells of a box, or null when its tiles are not loaded.</summary>
    Voxel[]? Read(CellBox box);
    /// <summary>Runs the dig (the shot's terraform template at its point, with no root); null, or why it could not
    /// start.</summary>
    string? Dig(BlastShot shot, out EntityId entity);
    /// <summary>Null when the game's material table is read; else why not yet (or not at all).</summary>
    string? MaterialsMissing();
    /// <summary>The item digging a material gives and the cells of it one item is; null for none.</summary>
    (uint Item, int CellsPerItem)? Yield(byte material);
    /// <summary>Gives the items; <paramref name="given"/> gets how many fitted (on the tick thread, later).</summary>
    void Give(EntityId player, uint item, int count, Action<int> given);
    /// <summary>Drops bag overflow at the blast; false if the game could not create the pickup.</summary>
    bool Drop(uint item, int count, WorldPosition at);
    /// <summary>Whether the player is still in the game.</summary>
    bool InGame(EntityId player);
}

internal sealed class BlastMining
{
    /// <summary>Total queued, waiting and running digs at most; a blast past that stays the game's.</summary>
    public const int MaxPending = 64;

    /// <summary>At most this many terrain snapshots and replacement spawns start in one step.</summary>
    public const int MaxStartsPerStep = 8;

    /// <summary>Steps a dig waits for its terraforming call before its cells are read anyway.</summary>
    public const int MaxWaitSteps = 30;

    /// <summary>Steps after its terraforming call before a dig's cells are read again (the call's step, then one more).</summary>
    public const int SettleSteps = 2;

    private const string AttachCapability = "abilities.natives.attach";
    private const string EcsCapability = "abilities.natives.ecs";

    private BlastCatalog? _catalog;
    private readonly IBlastWorld _world;
    private readonly Action<string> _line;

    // the players blast mining is in effect for (entity ids), replaced whole by the tick thread, read by the handlers
    private volatile uint[] _players = [];
    private readonly BlastSpawns _spawns = new();
    // Replays by their actual entity: coincident vanilla calls must never consume a replay marker.
    private readonly ConcurrentDictionary<uint, BlastShot> _ours = new();
    private readonly ConcurrentQueue<BlastShot> _pending = new();
    private int _pendingCount;
    private int _session;   // late give completions must not drop items in a different world
    // where blast mining's own digs ran (fixed point), from the terraforming handler
    private readonly ConcurrentQueue<(long X, long Y, long Z)> _dugAt = new();
    private volatile bool _taking;   // attached and the materials read: the handlers may take blasts
    private bool _failSaid, _ecsOffSaid, _materialsSaid;
    private readonly List<NativeAttachment> _handles = [];
    private int _digWatches, _spawnWatches;

    private sealed class Flight
    {
        public required BlastShot Shot;
        public required EntityId Entity;
        public required CellBox Box;
        public required Voxel[]? Before;
        public int Steps;
        public int DoneSteps;   // steps since its terraforming call ran; 0 = not yet
    }

    private readonly List<Flight> _flying = [];
    private readonly List<BlastShot> _waiting = [];
    private readonly Dictionary<(uint Player, byte Material), long> _carry = [];
    private long _taken, _dug, _failed, _full, _faults, _unread, _items, _short, _seen, _matched;
    private volatile string _skip = "";   // why the newest blast of a player with it was left to the game (counter log)

    public BlastMining(Action<string> line, IBlastWorld? world = null)
    {
        _line = line;
        _world = world ?? new KilnBlastWorld();
    }

    /// <summary>Blasts taken over since the world started (the game's dig canceled and queued).</summary>
    public long Taken => Interlocked.Read(ref _taken);
    /// <summary>Taken blasts dug again.</summary>
    public long Dug => Interlocked.Read(ref _dug);
    /// <summary>Taken blasts whose program could not be started (that blast dug nothing).</summary>
    public long Failed => Interlocked.Read(ref _failed);
    /// <summary>Blasts left to the game because the queue was full.</summary>
    public long Full => Interlocked.Read(ref _full);
    /// <summary>Calls the handlers could not read (left to the game).</summary>
    public long Faults => Interlocked.Read(ref _faults);
    /// <summary>Taken blasts whose cells could not be read (dug, but nothing counted).</summary>
    public long Unread => Interlocked.Read(ref _unread);
    /// <summary>Items given for blasts.</summary>
    public long Items => Interlocked.Read(ref _items);
    /// <summary>Items that neither fitted in the bag nor could be dropped.</summary>
    public long Short => Interlocked.Read(ref _short);
    /// <summary>Blast digs the terraforming handler was called for.</summary>
    public long Seen => Interlocked.Read(ref _seen);
    /// <summary>Blast digs tied to a player's explosion by their spawn point.</summary>
    public long Matched => Interlocked.Read(ref _matched);
    /// <summary>Why the newest blast looked at was left to the game ("" when none was).</summary>
    public string Skip => _skip;

    /// <summary>The handlers take blasts in this world.</summary>
    public bool Taking => _taking;

    /// <summary>The players blast mining is in effect for now.</summary>
    public IReadOnlyList<uint> Players => _players;

    /// <summary>Each dig once counted (tick thread): the dig, null or why it could not run, the matter removed per
    /// material (fill units), the items given (item, count). The loot server writes it to the counter log.</summary>
    public Action<BlastShot, string?, IReadOnlyDictionary<byte, long>, IReadOnlyList<(uint Item, int Count)>>? Ran { get; set; }

    // ---------------------------------------------------------------------------------------------- tick thread ------

    /// <summary>Once per step: the players it is in effect for (BlastRules.Mines, once their own settings or the world's
    /// defaults apply). The handlers' set is replaced only when it changed.</summary>
    public void SetPlayers(IReadOnlyCollection<uint> players)
    {
        var now = _players;
        if (now.Length == players.Count)
        {
            var same = true;
            foreach (var p in players)
                if (Array.IndexOf(now, p) < 0) { same = false; break; }
            if (same) return;
        }
        _players = [.. players];
    }

    /// <summary>Queues one taken dig (any thread). False when the queue is full: the caller leaves the blast to the
    /// game.</summary>
    public bool Offer(in BlastShot shot)
    {
        if (Interlocked.Increment(ref _pendingCount) > MaxPending)
        {
            Interlocked.Decrement(ref _pendingCount);
            Interlocked.Increment(ref _full);
            return false;
        }
        _pending.Enqueue(shot);
        Interlocked.Increment(ref _taken);
        return true;
    }

    /// <summary>Notes that one of blast mining's own digs ran at (x, y, z) (fixed point; any thread).</summary>
    public void DugAt(long x, long y, long z) => _dugAt.Enqueue((x, y, z));

    /// <summary>Each Pre (tick thread): counts the digs that ran, then reads and runs the queued ones.</summary>
    public void Step()
    {
        if (!_taking && _handles.Count > 0) _taking = Ready();
        if (_handles.Count > 0 && !_ecsOffSaid && EcsOff())
        {
            _ecsOffSaid = true;   // the handlers read no root then: every blast stays the game's
            _line($"blast mining: {EcsCapability} went off ({Capabilities.Why(EcsCapability)}): a blast's player cannot be read, so bombs and arrows give what the game gives in this world");
        }
        while (_dugAt.TryDequeue(out var d))
        {
            var at = BlastRules.PositionOf(d.X, d.Y, d.Z);
            foreach (var f in _flying)
                if (f.DoneSteps == 0 && Near(f.Shot.At, at)) { f.DoneSteps = 1; break; }
        }
        for (var i = 0; i < _flying.Count; i++)
        {
            var f = _flying[i];
            f.Steps++;
            if (f.DoneSteps > 0) f.DoneSteps++;
            if (f.DoneSteps <= SettleSteps && f.Steps < MaxWaitSteps) continue;   // not run yet, or ran this step
            _flying.RemoveAt(i--);
            _ours.TryRemove(f.Entity.Value, out _);
            try { Count(f); }
            finally { Interlocked.Decrement(ref _pendingCount); }
        }
        while (_pending.TryDequeue(out var shot)) _waiting.Add(shot);
        var started = new List<CellBox>();
        var starts = 0;
        for (var i = 0; i < _waiting.Count && starts < MaxStartsPerStep; i++)
        {
            var shot = _waiting[i];
            CellBox? at = null;
            try { at = _world.BoxAround(shot.At, shot.Range + 1.0); }
            catch (Exception) { }   // kiln.build went off: the blast still digs, uncounted
            var box = at ?? default;
            // a dig whose cells another one is still changing waits for it, so each counts only its own
            if (at is not null && (_flying.Any(f => BlastRules.Overlap(f.Box, box)) || started.Any(b => BlastRules.Overlap(b, box)))) continue;
            _waiting.RemoveAt(i--);
            starts++;
            Voxel[]? before = null;
            try { before = at is null ? null : _world.Read(box); }
            catch (Exception) { }
            // The spawned entity, not its point, identifies our replacement call.
            var entity = EntityId.None;
            string? why;
            try { why = _world.Dig(shot, out entity); }
            catch (Exception e) { why = e.Message; }
            if (why is null && entity.IsNone) why = "the replacement has no entity";
            if (why is not null)
            {
                Interlocked.Increment(ref _failed);
                Interlocked.Decrement(ref _pendingCount);
                Ran?.Invoke(shot, why, Empty, []);
                if (!_failSaid)
                {
                    _failSaid = true;
                    _line($"blast mining: a blast could not be dug for player {shot.Player} ({why}); it dug nothing (logged once per world)");
                }
                continue;
            }
            _ours[entity.Value] = shot;
            Interlocked.Increment(ref _dug);
            started.Add(box);
            _flying.Add(new Flight { Shot = shot, Entity = entity, Box = box, Before = before });
        }
    }

    private static readonly IReadOnlyDictionary<byte, long> Empty = new SortedDictionary<byte, long>();

    private static bool Near(WorldPosition a, WorldPosition b) =>
        Math.Abs(a.X - b.X) < 0.0625 && Math.Abs(a.Y - b.Y) < 0.0625 && Math.Abs(a.Z - b.Z) < 0.0625;

    // the dig has run: what it removed, what that is worth, given to the player
    private void Count(Flight f)
    {
        var session = _session;
        Voxel[]? after = null;
        if (f.Before is not null)
        {
            try { after = _world.Read(f.Box); }
            catch (Exception) { }
        }
        if (f.Before is null || after is null)
        {
            Interlocked.Increment(ref _unread);
            Ran?.Invoke(f.Shot, "its cells could not be read", Empty, []);
            return;
        }
        var removed = BlastRules.Removed(f.Before, after);
        var given = new List<(uint, int)>();
        var player = f.Shot.Player;
        if (_world.InGame(player))
        {
            foreach (var (material, fill) in removed)
            {
                if (_world.Yield(material) is not { } y || y.Item == 0) continue;
                var key = (player.Value, material);
                var carry = _carry.TryGetValue(key, out var c) ? c : 0;
                var n = BlastRules.Items(ref carry, fill, y.CellsPerItem);
                _carry[key] = carry;
                if (n <= 0) continue;
                given.Add((y.Item, n));
                var want = n;
                _world.Give(player, y.Item, n, got =>
                {
                    if (session != _session) return;
                    got = Math.Clamp(got, 0, want);
                    Interlocked.Add(ref _items, got);
                    var left = want - got;
                    if (left <= 0) return;
                    try { if (_world.Drop(y.Item, left, f.Shot.At)) return; }
                    catch (Exception) { }
                    Interlocked.Add(ref _short, left);
                });
            }
        }
        Ran?.Invoke(f.Shot, null, removed, given);
    }

    /// <summary>A server world's start (tick thread): attaches the handlers to the game's blast programs. Returns the
    /// kiln.log line that says whether blasts can be taken over in this world.</summary>
    public string Start()
    {
        Stop();
        _failSaid = _ecsOffSaid = _materialsSaid = false;
        Interlocked.Exchange(ref _taken, 0);
        Interlocked.Exchange(ref _dug, 0);
        Interlocked.Exchange(ref _failed, 0);
        Interlocked.Exchange(ref _full, 0);
        Interlocked.Exchange(ref _faults, 0);
        Interlocked.Exchange(ref _unread, 0);
        Interlocked.Exchange(ref _items, 0);
        Interlocked.Exchange(ref _short, 0);
        Interlocked.Exchange(ref _seen, 0);
        Interlocked.Exchange(ref _matched, 0);
        _skip = "";
        if (!Capabilities.Is(AttachCapability))
            return $"blast mining: off in this world: {AttachCapability} is not available ({Capabilities.Why(AttachCapability)}); bombs and arrows give what the game gives";
        // the ECS bridge (a blast's root) qualifies at the world's first Kiln native call, a watched blast's included:
        // pending at the world's start is fine, only a refusal is final
        if (EcsOff())
            return $"blast mining: off in this world: {EcsCapability} is not available ({Capabilities.Why(EcsCapability)}), so a blast's player cannot be read; bombs and arrows give what the game gives";
        try
        {
            if (!Capabilities.Is("kiln.gamedata")) return "blast mining: off in this world: game data is unavailable";
            _catalog = BlastCatalog.Resolve(name =>
            {
#pragma warning disable KILN121 // capability checked above; a later loss is caught below
                var t = Content.Templates.Get(name);
                return t is null ? null : (t.Guid, t.Get("Impact.program").Guid);
#pragma warning restore KILN121
            });
        }
        catch (Exception e)
        {
            return $"blast mining: off in this world: blast templates could not be read ({e.Message})";
        }
        if (_catalog is null) return "blast mining: off in this world: blast templates or programs are missing";
        var refused = new List<string>();
        _digWatches = Watch(_catalog.Programs, "terraforming", NativeStage.Before, OnTerraforming, refused);
        _spawnWatches = Watch(_catalog.Spawners, "spawnEntity", NativeStage.Before, OnSpawn, refused);
        if (_digWatches == 0)
        {
            Stop();
            return $"blast mining: off in this world: no blast program could be watched ({string.Join("; ", refused)})";
        }
        _taking = Ready();
        return $"blast mining: watching {_digWatches} of {_catalog.Programs.Count} blast programs and {_spawnWatches} of " +
               $"{_catalog.Spawners.Count} explosions" +
               (refused.Count > 0 ? $" (not: {string.Join("; ", refused)})" : "") +
               (_taking ? "" : "; waiting for the game's material table");
    }

    private int Watch(IReadOnlyList<(Guid Program, string What)> programs, string native, NativeStage stage, NativeWrapHandler handler, List<string> refused)
    {
        var n = 0;
        foreach (var (guid, what) in programs)
        {
            try
            {
#pragma warning disable KILN121 // checked by the caller: abilities.natives.attach
                var r = Abilities.Natives.Attach(Abilities.Programs.IdOf(guid), native, stage, handler);
#pragma warning restore KILN121
                if (r.Ok && r.Handle is { } h) { _handles.Add(h); n++; }
                else refused.Add($"{what}: {r.Reason}");
            }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
            {
                refused.Add($"{what}: {e.Message}");
            }
        }
        return n;
    }

    /// <summary>The world's stop (tick thread): detaches; queued and running digs are dropped (the world is going).</summary>
    public void Stop()
    {
        _session++;
        _taking = false;
        foreach (var h in _handles)
        {
            try { h.Dispose(); }
            catch (Exception) { }
        }
        _handles.Clear();
        while (_pending.TryDequeue(out _)) { }
        Interlocked.Exchange(ref _pendingCount, 0);
        while (_dugAt.TryDequeue(out _)) { }
        _flying.Clear();
        _waiting.Clear();
        _carry.Clear();
        _spawns.Clear();
        _ours.Clear();
        _players = [];
    }

    /// <summary>Where the attachments stand, for the counter log ("active 8", "pending 2, active 6").</summary>
    public string States()
    {
        if (_handles.Count == 0) return "none";
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var h in _handles)
        {
            var s = h.State.ToString().ToLowerInvariant();
            counts[s] = counts.TryGetValue(s, out var n) ? n + 1 : 1;
        }
        return string.Join(", ", counts.Select(kv => $"{kv.Key} {kv.Value}"));
    }

    private static bool EcsOff() => Capabilities.Get(EcsCapability).State == CapabilityState.Unavailable;

    /// <summary>Whether a blast's player can be read now (abilities.natives.ecs: on, pending, off), for the counter log.</summary>
    public static string EcsState() => Capabilities.Get(EcsCapability).State.ToString().ToLowerInvariant();

    private bool Ready()
    {
        if (_world.MaterialsMissing() is { } why)
        {
            if (!_materialsSaid)
            {
                _materialsSaid = true;
                _line($"blast mining: the game's material table is not read yet ({why}); blasts stay the game's until it is");
            }
            return false;
        }
        if (_materialsSaid) _line("blast mining: ready");
        return true;
    }

    // ------------------------------------------------------------------------- the game's Impact program thread ------

    [StructLayout(LayoutKind.Sequential, Size = BlastRules.TransformSize)]
    private struct RawTransform { public long X, Y, Z; }

    [StructLayout(LayoutKind.Sequential, Size = BlastDamage.Size)]
    private struct RawDamage { public int Soft, SlightlyHard, ModeratelyHard, Hard, VeryHard; }

    /// <summary>Before spawnEntity in a watched explosion: notes a player's blast terraform and where it will dig.</summary>
    private void OnSpawn(ref NativeCall call)
    {
        var players = _players;
        if (players.Length == 0 || !_taking || call.Decided) return;
        try
        {
            if (call.ArgCount < BlastRules.SpawnMinArgs || !call.IsConnected(BlastRules.SpawnArgTemplate) ||
                !call.IsConnected(BlastRules.SpawnArgTransform)) return;
            if (call.VariableType(BlastRules.SpawnArgTemplate) != BlastRules.TemplateType) return;
            var template = call.GetU32(BlastRules.SpawnArgTemplate);
            if (_catalog is null || !_catalog.Terraforms.ContainsKey(template)) return;   // not a bomb's or an arrow's dig
            var root = ImpactNativeAccess.Context(ref call).Root;
            if (root.IsNone || Array.IndexOf(players, root.Value) < 0) return;
            ref var t = ref ImpactNativeAccess.Ref<RawTransform>(ref call, BlastRules.SpawnArgTransform, BlastRules.TransformType);
            _spawns.Add(t.X, t.Y, t.Z, root.Value, template, Environment.TickCount64);
        }
        catch (Exception)
        {
            Interlocked.Increment(ref _faults);   // the spawn is the game's either way; that dig stays the game's
        }
    }

    /// <summary>Before the game's terraforming native in a watched blast program.</summary>
    private void OnTerraforming(ref NativeCall call)
    {
        if (call.Decided) return;
        var players = _players;
        var ours = !_ours.IsEmpty;
        if (players.Length == 0 && !ours) { Interlocked.Increment(ref _seen); return; }   // nobody has it: nothing but this check
        try
        {
            if (call.ArgCount < BlastRules.MinArgs) { _skip = $"{call.ArgCount} arguments"; return; }
            if (call.IsConnected(BlastRules.ArgRoot)) { _skip = "it has a root"; return; }   // a dig with a root is the game's own player dig
            if (!call.IsConnected(BlastRules.ArgTransform)) { _skip = "an argument is not set"; return; }
            ref var t = ref ImpactNativeAccess.Ref<RawTransform>(ref call, BlastRules.ArgTransform, BlastRules.TransformType);
            var now = Environment.TickCount64;
            if (ours && _ours.TryRemove(call.Self.Value, out var replay))
            {
                // A template reinitializes its configs. Restore the arguments of the canceled call, including a
                // radius or damage changed by another attachment, rather than applying its defaults a second time.
                ref var replayDamage = ref ImpactNativeAccess.Ref<RawDamage>(ref call, BlastRules.ArgDamage, BlastRules.DamageType);
                replayDamage = new RawDamage { Soft = replay.Damage.Soft, SlightlyHard = replay.Damage.SlightlyHard,
                    ModeratelyHard = replay.Damage.ModeratelyHard, Hard = replay.Damage.Hard, VeryHard = replay.Damage.VeryHard };
                if (!call.SetFloat(BlastRules.ArgRange, replay.Range)) throw new InvalidOperationException("replacement radius is unreadable");
                t.X = BlastRules.FixedOf(replay.At.X); t.Y = BlastRules.FixedOf(replay.At.Y); t.Z = BlastRules.FixedOf(replay.At.Z);
                DugAt(t.X, t.Y, t.Z);   // blast mining's own dig: it runs, and its cells are read a step later
                return;
            }
            Interlocked.Increment(ref _seen);
            if (players.Length == 0) return;
            if (!_taking) { _skip = "not ready"; return; }
            if (!call.IsConnected(BlastRules.ArgType) || !call.IsConnected(BlastRules.ArgDamage) ||
                !call.IsConnected(BlastRules.ArgRange)) { _skip = "an argument is not set"; return; }
            // a bomb's terraform is its own root, an arrow's keeps the player: the explosion that spawned it at this point
            // says whose it is either way
            var context = ImpactNativeAccess.Context(ref call);
            if (!context.TryRead<Ecs.ImpactHierarchy>(call.Self, out var h) ||
                !context.TryRead<Ecs.Faction>(call.Self, out var faction)) return;
            uint permission = h.permissionCheckId;
            if (permission == 0 || (byte)faction.faction != BlastRules.PlayerFaction || h.weaponPideId.id != 0) return;
            // Only replay the two exact hierarchies we know how to preserve. A different permission actor, parent,
            // root, weapon or faction stays vanilla, rather than gaining this player's edit rights.
            var rooted = h.rootImpactId.id == permission && h.parentImpactId.id == permission;
            if (!rooted && (h.rootImpactId.id != call.Self.Value || h.parentImpactId.id != 0)) return;
            var (player, template) = _spawns.Take(t.X, t.Y, t.Z, now, permission);
            if (player == 0 || Array.IndexOf(players, player) < 0) { _skip = "no explosion of a player with it spawned it"; return; }   // an enemy's, a barrel's, the world's, another player's
            Interlocked.Increment(ref _matched);
            var type = ImpactNativeAccess.Ref<byte>(ref call, BlastRules.ArgType, BlastRules.TerraformingTypeType);
            if (call.VariableType(BlastRules.ArgRange) != BlastRules.FloatType) { _skip = "its radius is not a number"; return; }
            var range = call.GetFloat(BlastRules.ArgRange);
            ref var d = ref ImpactNativeAccess.Ref<RawDamage>(ref call, BlastRules.ArgDamage, BlastRules.DamageType);
            var at = BlastRules.PositionOf(t.X, t.Y, t.Z);
            var damage = new BlastDamage(d.Soft, d.SlightlyHard, d.ModeratelyHard, d.Hard, d.VeryHard);
            if (BlastRules.Refusal(type, range, damage, at) is { } why) { _skip = why; return; }
            if (_catalog is null || !_catalog.Terraforms.TryGetValue(template, out var terra)) return;
            if (!Offer(new BlastShot(new EntityId(player), at, range, damage, template, rooted, terra.Template, terra.Name))) { _skip = "the queue is full"; return; }
            call.Cancel();   // the game's dig does not run; the same template digs at the same point in the next step
        }
        catch (Exception e)
        {
            Interlocked.Increment(ref _faults);   // the game's dig runs
            _skip = "unreadable: " + e.GetType().Name;
        }
    }
}

/// <summary>Kiln's world for blast mining (tick thread).</summary>
internal sealed class KilnBlastWorld : IBlastWorld
{
    private const string Tag = "kiln-auto-loot-blast";
    private VoxelMaterialCatalog? _materials;

#pragma warning disable KILN121 // MaterialsMissing asks for kiln.build first; a later loss throws, and the caller digs uncounted
    public CellBox BoxAround(WorldPosition at, double half) => Build.BoxAround(at, half, half, half);

    public Voxel[]? Read(CellBox box) => Build.TryRead(box, out var cells) ? cells : null;
#pragma warning restore KILN121

    /// <summary>Kiln's RunImpact: the blast's own terraform template at the dig's point with the game's hierarchy and
    /// faction for it (BlastRules.Hierarchy: a bomb's with the player as its permission check, an arrow's with the
    /// player as root). Its program and configs are the game's: the same dig the canceled call would have made.</summary>
    public string? Dig(BlastShot s, out EntityId entity)
    {
        entity = EntityId.None;
        if (s.TemplateGuid == Guid.Empty) return "the blast template did not resolve";
        var task = Abilities.RunImpact(s.TemplateGuid, s.At, s.Rooted
            ? new ImpactOptions { Root = s.Player, Tag = Tag }
            : new ImpactOptions
            {
                Root = EntityId.None,
                Faction = BlastRules.PlayerFaction,
                Components = [SpawnComponent.Of("ImpactHierarchy", BlastRules.Hierarchy(s.Player.Value))],
                Tag = Tag,
            });
        if (task.IsFaulted) return task.Exception?.GetBaseException().Message ?? "faulted";
        entity = task.Result;
        return null;
    }

    public string? MaterialsMissing()
    {
        if (!Capabilities.Is("kiln.build")) return "kiln.build is not available: " + Capabilities.Why("kiln.build");
        if (_materials is { Available: true }) return null;
        try
        {
            _materials = Content.TryGetVoxelMaterials("en-us");
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException)
        {
            return e.Message;
        }
        return _materials switch
        {
            null => "being read",
            { Available: false } m => m.Reason,
            _ => null,
        };
    }

    public (uint Item, int CellsPerItem)? Yield(byte material) =>
        _materials?.Get(material) is { LootItem.IsNone: false, ExchangeRate: { } rate } m && rate > 0 ? (m.LootItem.Value, rate) : null;

    public void Give(EntityId player, uint item, int count, Action<int> given) => _ = GiveAsync(player, item, count, given);

    private static async Task GiveAsync(EntityId player, uint item, int count, Action<int> given)
    {
        var got = 0;
        try { got = (await Kiln.Items.Give(player, new ItemId(item), count, null, GiveOptions.Notify)).Done; }
        catch (Exception) { }
        given(got);
    }

    public bool Drop(uint item, int count, WorldPosition at)
    {
        if (!Capabilities.Is("spawn.world")) return false;
        // A pickup holds at most 65535. Terrain reads are bounded, so even the largest accepted blast needs only a
        // handful of these. Do not track transient loot as a mod-owned entity for cleanup.
        while (count > 0)
        {
            var n = Math.Min(count, 65535);
            var task = Spawn.Item(item, n, at, options: new SpawnOptions { Flags = SpawnFlags.NoTrack, Tag = Tag });
            if (task.IsFaulted || task.Result.IsNone) return false;
            count -= n;
        }
        return true;
    }

    public bool InGame(EntityId player) =>
#pragma warning disable KILN121 // the loot server runs blast mining only with kiln.players on
        Kiln.Players.Find(player) is { State: PlayerState.InGame };
#pragma warning restore KILN121
}
