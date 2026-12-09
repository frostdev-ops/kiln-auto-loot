// SPDX-License-Identifier: MIT
// Observe only. The explosion spawns its terraform entity in one step; before that entity runs in the next step,
// Pre can read its template volume. The native's Before/After attachments only note calls and their arguments.
// Post (after WaitWorldJobs) reads the cells again; the next Pre pays, after all Post build notices arrived.
// Nothing here cancels, changes, holds or reruns any game action. A late/missing snapshot just gives no extra loot.
using System.Runtime.InteropServices;
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

internal readonly record struct BlastPlayerSession(uint Handle, ulong JoinedStep);

/// <summary>One vanilla terraforming call; pure data copied by the attachments, never a retained NativeCall.</summary>
internal readonly record struct BlastDigCall(uint Impact, uint Self, uint Site, uint Program, WorldPosition At,
    float Range, BlastDamage Damage, uint Player, bool HasRoot = false, byte Type = BlastRules.Remove, bool Decided = false, bool FootprintKnown = true);

/// <summary>Tick-thread reads and item delivery only. There deliberately is no API here to destroy terrain.</summary>
internal interface IBlastWorld
{
    CellBox BoxAround(WorldPosition at, double half);
    Voxel[]? Read(CellBox box);
    string? MaterialsMissing();
    (uint Item, int CellsPerItem)? Yield(byte material);
    void Give(EntityId player, uint item, int count, Action<int> given);
    bool Drop(uint item, int count, WorldPosition at);
    BlastPlayerSession? Session(EntityId player);
    Guid? TemplateOf(EntityId entity);
}

internal sealed class BlastMining
{
    public const int MaxPending = 64, MaxStartsPerStep = 8, MaxEdits = 512, MaxWaitSteps = 4;
    private readonly IBlastWorld _world;
    private readonly Action<string> _line;
    private readonly object _gate = new();
    private readonly List<Observation> _observations = [];
    private readonly List<Observation> _stepBuf = [];
    private readonly List<Observation> _afterBuf = [];
    private readonly List<Edit> _edits = [];
    private readonly List<NativeAttachment> _handles = [];
    private readonly List<EventSubscription> _subscriptions = [];
    private readonly Dictionary<(uint Player, BlastPlayerSession Session, byte Material), long> _carry = [];
    private readonly Dictionary<uint, (uint Program, float Radius)> _templates = [];
    private BlastCatalog? _catalog;
    private volatile uint[] _players = [];
    private volatile bool _taking;
    private bool _materialsSaid;
    private long _sequence, _unknown;
    private int _session;
    private long _taken, _dug, _failed, _full, _faults, _unread, _items, _short, _seen, _matched, _conflicts;
    private volatile string _skip = "";

    private sealed class Observation(BlastShot shot, uint program)
    {
        public BlastShot Shot = shot;
        public readonly uint Program = program;
        public CellBox Box;
        public Voxel[]? Before, After;
        public BlastPlayerSession? PlayerSession;
        public Edit? Own;
        public long Start, Unknown;
        public int Age;
        public bool Seen, Completed, Invalid;
    }

    private sealed class Edit(long sequence, BlastDigCall call)
    {
        public readonly long Sequence = sequence;
        public BlastDigCall Call = call;
        public CellBox? Box;
        public bool Finished;
    }

    public BlastMining(Action<string> line, IBlastWorld? world = null) { _line = line; _world = world ?? new KilnBlastWorld(); }
    public long Taken => Interlocked.Read(ref _taken);
    public long Dug => Interlocked.Read(ref _dug);
    public long Failed => Interlocked.Read(ref _failed);
    public long Full => Interlocked.Read(ref _full);
    public long Faults => Interlocked.Read(ref _faults);
    public long Unread => Interlocked.Read(ref _unread);
    public long Items => Interlocked.Read(ref _items);
    public long Short => Interlocked.Read(ref _short);
    public long Seen => Interlocked.Read(ref _seen);
    public long Matched => Interlocked.Read(ref _matched);
    public long Conflicts => Interlocked.Read(ref _conflicts);
    public string Skip => _skip;
    public bool Taking => _taking;
    public IReadOnlyList<uint> Players => _players;
    public Action<BlastShot, string?, IReadOnlyDictionary<byte, long>, IReadOnlyList<(uint Item, int Count)>>? Ran { get; set; }

    private static bool ContainsPlayer(uint[] players, uint id)
    {
        for (var i = 0; i < players.Length; i++)
            if (players[i] == id) return true;
        return false;
    }

    public void SetPlayers(IReadOnlyCollection<uint> players)
    {
        var now = _players;
        if (players.Count == 0)
        {
            if (now.Length != 0) _players = [];
            return;
        }
        if (players is IReadOnlyList<uint> list && now.Length == list.Count)
        {
            var same = true;
            for (var i = 0; i < list.Count; i++)
            {
                if (ContainsPlayer(now, list[i])) continue;
                same = false;
                break;
            }
            if (same) return;
        }
        else if (now.Length == players.Count)
        {
            var same = true;
            foreach (var p in players)
            {
                if (ContainsPlayer(now, p)) continue;
                same = false;
                break;
            }
            if (same) return;
        }
        _players = [.. players];
    }

    /// <summary>An explosion spawned a dig. A full table loses only the bonus, never the dig.</summary>
    public bool Offer(in BlastShot shot, uint program = 0)
    {
        lock (_gate)
        {
            if (_observations.Count >= MaxPending) { Interlocked.Increment(ref _full); return false; }
            _observations.Add(new Observation(shot, program));
            Interlocked.Increment(ref _taken);
            return true;
        }
    }

    /// <summary>Pre: finish last Post's measurements, then snapshot up to eight newly spawned digs.</summary>
    public void Step()
    {
        if (!_taking && _handles.Count > 0) _taking = Ready();
        _stepBuf.Clear();
        lock (_gate)
        {
            if (_observations.Count > 0) _stepBuf.AddRange(_observations);
        }
        var starts = 0;
        for (var i = 0; i < _stepBuf.Count; i++)
        {
            var o = _stepBuf[i];
            if (o.Completed)
            {
                try { Count(o); }
                catch (Exception) { Interlocked.Increment(ref _faults); }
                finally { Remove(o); }
                continue;
            }
            if (++o.Age > MaxWaitSteps || o.Invalid) { Interlocked.Increment(ref _unread); Remove(o); continue; }
            if (o.Before is not null || o.Seen || starts >= MaxStartsPerStep) continue;
            starts++;
            try
            {
                o.Box = _world.BoxAround(o.Shot.At, o.Shot.Range + 1.0);
                o.PlayerSession = _world.Session(o.Shot.Player);
                lock (_gate) { o.Start = _sequence; o.Unknown = _unknown; }
                o.Before = _world.Read(o.Box);
                if (o.Before is null || o.Before.Length != o.Box.Count || o.PlayerSession is null) o.Invalid = true;
            }
            catch (Exception) { o.Invalid = true; Interlocked.Increment(ref _failed); }
        }
        _stepBuf.Clear();
        PruneEdits();
    }

    /// <summary>Post: the game's jobs have finished. Read once, without extending the window into another sim step.</summary>
    public void AfterStep()
    {
        _afterBuf.Clear();
        lock (_gate)
        {
            for (var i = 0; i < _observations.Count; i++)
            {
                var o = _observations[i];
                if (o.Seen && !o.Completed) _afterBuf.Add(o);
            }
        }
        for (var i = 0; i < _afterBuf.Count; i++)
        {
            var o = _afterBuf[i];
            try
            {
                if (!o.Invalid && o.Before is not null && o.Own is { Finished: true } own &&
                    _world.TemplateOf(new EntityId(own.Call.Self)) == o.Shot.TemplateGuid)
                    o.After = _world.Read(o.Box);
            }
            catch (Exception) { Interlocked.Increment(ref _failed); }
            finally { o.Completed = true; }
        }
        _afterBuf.Clear();
    }

    private void Remove(Observation o) { lock (_gate) _observations.Remove(o); }
    private void PruneEdits()
    {
        lock (_gate)
        {
            if (_edits.Count == 0) return;
            var hasActive = false;
            var oldest = long.MaxValue;
            for (var i = 0; i < _observations.Count; i++)
            {
                var o = _observations[i];
                if (o.Before is null) continue;
                hasActive = true;
                if (o.Start < oldest) oldest = o.Start;
            }
            if (!hasActive) { _edits.Clear(); return; }
            for (var i = _edits.Count - 1; i >= 0; i--)
                if (_edits[i].Sequence <= oldest) _edits.RemoveAt(i);
        }
    }

    /// <summary>Before ANY terraform, including pickaxes and blasts without the switch. It never decides the call.</summary>
    public void BeforeDig(BlastDigCall call)
    {
        lock (_gate)
        {
            if (_observations.Count == 0) return;
            Interlocked.Increment(ref _seen);
            if (call.Decided) _unknown++; // an earlier wrapper may have run at a different, now hidden footprint
            var candidates = _observations.Where(o => !o.Seen && o.Program == call.Program &&
                o.Shot.Player.Value == call.Player && Near(o.Shot.At, call.At)).Take(2).ToArray();
            Observation? candidate = candidates.Length == 1 ? candidates[0] : null;
            if (candidates.Length > 1) foreach (var o in candidates) o.Invalid = true;
            if (candidate is not null)
            {
                candidate.Seen = true;
                if (candidate.Before is null || call.Decided || call.HasRoot || !call.FootprintKnown ||
                    BlastRules.Refusal(call.Type, call.Range, call.Damage, call.At) is not null) candidate.Invalid = true;
            }
            var edit = AddEdit(call);
            if (candidate is not null && !candidate.Invalid && edit is not null)
            {
                candidate.Own = edit;
                Interlocked.Increment(ref _matched);
            }
        }
    }

    /// <summary>After ANY terraform: preserve its final footprint too, if another attachment changed an argument.</summary>
    public void AfterDig(BlastDigCall call)
    {
        lock (_gate)
        {
            var edit = _edits.LastOrDefault(e => !e.Finished && e.Call.Impact == call.Impact &&
                e.Call.Self == call.Self && e.Call.Site == call.Site);
            if (edit is null) return;
            // Keep both footprints if the call changed. The old one may already have run via CallOriginal in a wrapper.
            if (edit.Call.At != call.At || edit.Call.Range != call.Range)
            {
                var previous = AddEdit(edit.Call);
                if (previous is not null) previous.Finished = true;
            }
            if (!call.FootprintKnown || call.Type != BlastRules.Remove) _unknown++;
            edit.Call = call;
            edit.Finished = true;
            var observation = _observations.FirstOrDefault(o => ReferenceEquals(o.Own, edit));
            if (observation is not null)
            {
                observation.Shot = observation.Shot with { At = call.At, Range = call.Range, Damage = call.Damage };
                if (call.HasRoot || !call.FootprintKnown || BlastRules.Refusal(call.Type, call.Range, call.Damage, call.At) is not null) observation.Invalid = true;
                Interlocked.Increment(ref _dug);
            }
        }
    }

    private Edit? AddEdit(BlastDigCall call)
    {
        if (!_observations.Any(o => o.Before is not null)) return null;
        if (!call.FootprintKnown || call.Type != BlastRules.Remove || !ValidFootprint(call.At, call.Range) || _edits.Count >= MaxEdits)
        {
            _unknown++; _edits.Clear(); return null;  // every active snapshot loses credit on lost edit coverage
        }
        var edit = new Edit(++_sequence, call);
        _edits.Add(edit);
        return edit;
    }

    /// <summary>A Kiln voxel write/edit, with exact cell bounds (the event is synchronous before the write).</summary>
    public void Edited(CellBox box)
    {
        lock (_gate)
        {
            if (!_observations.Any(o => o.Before is not null)) return;
            if (_edits.Count >= MaxEdits) { _unknown++; _edits.Clear(); return; }
            _edits.Add(new Edit(++_sequence, default) { Box = box, Finished = true });
        }
    }

    /// <summary>Unknown bounds/arguments or an unobservable call: under-credit, never infer that nothing changed.</summary>
    public void UnknownEdit() { lock (_gate) if (_observations.Any(o => o.Before is not null)) _unknown++; }

    private void Built(BuildEvent e)
    {
        lock (_gate)
        {
            if (!_observations.Any(o => o.Before is not null)) return;
            // Rooted native calls (pickaxes) already have exact bounds in the edit ledger. No-root blasts do not
            // produce BuildEvent: gameplay's hook requires its player argument. A direct, unobserved build edit taints
            // the window instead of pretending its cursor point is its whole footprint.
            if (e.Kind == BuildKind.Terraform && _edits.Any(x => x.Box is null && x.Call.HasRoot &&
                x.Call.Player == e.Player.Value && Near(x.Call.At, e.Position))) return;
            _unknown++;
        }
    }

    public void Left(EntityId player)
    {
        lock (_gate) _observations.RemoveAll(o => o.Shot.Player == player);
        foreach (var key in _carry.Keys.Where(k => k.Player == player.Value).ToArray()) _carry.Remove(key);
    }

    private static readonly IReadOnlyDictionary<byte, long> Empty = new SortedDictionary<byte, long>();
    private void Count(Observation o)
    {
        string? why = null;
        CellBox credit = default;
        if (o.Invalid || o.Before is null || o.After is null || o.Before.Length != o.Box.Count || o.After.Length != o.Box.Count)
            why = "no complete pre-dig and post-dig read";
        else
        {
            credit = _world.BoxAround(o.Shot.At, o.Shot.Range + 1.0);
            if (!BlastRules.Contains(o.Box, credit)) why = "the final dig extends outside its snapshot";
            lock (_gate)
            {
                if (o.Unknown != _unknown) why = "an edit could not be bounded";
                else foreach (var edit in _edits)
                {
                    if (edit.Sequence <= o.Start || ReferenceEquals(edit, o.Own)) continue;
                    var box = edit.Box ?? _world.BoxAround(edit.Call.At, edit.Call.Range + 1.0);
                    if (BlastRules.Overlap(credit, box)) { why = "another edit overlaps this dig"; break; }
                }
            }
        }
        if (why is not null)
        {
            if (why.Contains("edit", StringComparison.Ordinal)) Interlocked.Increment(ref _conflicts);
            else Interlocked.Increment(ref _unread);
            _skip = why;
            Ran?.Invoke(o.Shot, why, Empty, []);
            return;
        }
        var removed = BlastRules.RemovedIn(o.Before!, o.After!, o.Box, credit);
        var given = new List<(uint, int)>();
        var player = o.Shot.Player;
        var session = _session;
        if (Array.IndexOf(_players, player.Value) >= 0 && o.PlayerSession is { } identity && _world.Session(player) == identity)
        {
            foreach (var (material, fill) in removed)
            {
                if (_world.Yield(material) is not { Item: not 0 } yield) continue;
                var key = (player.Value, identity, material);
                var carry = _carry.GetValueOrDefault(key);
                var count = BlastRules.Items(ref carry, fill, yield.CellsPerItem);
                _carry[key] = carry;
                if (count <= 0) continue;
                given.Add((yield.Item, count));
                _world.Give(player, yield.Item, count, got =>
                {
                    if (session != _session || _world.Session(player) != identity) return;
                    got = Math.Clamp(got, 0, count);
                    Interlocked.Add(ref _items, got);
                    var left = count - got;
                    if (left == 0) return;
                    try { if (_world.Drop(yield.Item, left, o.Shot.At)) return; } catch (Exception) { }
                    Interlocked.Add(ref _short, left);
                });
            }
        }
        Ran?.Invoke(o.Shot, null, removed, given);
    }

    public string Start()
    {
        Stop();
        _taken = _dug = _failed = _full = _faults = _unread = _items = _short = _seen = _matched = _conflicts = 0;
        _skip = ""; _materialsSaid = false;
        if (!Capabilities.Is("abilities.natives.attach") || !Capabilities.Is("kiln.gamedata"))
            return "blast mining: off in this world: native observation or game data is unavailable";
        try
        {
#pragma warning disable KILN121 // all failures leave the game untouched
            _catalog = BlastCatalog.Resolve(name => Content.Templates.Get(name) is { } t ? (t.Guid, t.Get("Impact.program").Guid) : null);
            if (_catalog is null) return "blast mining: off in this world: blast templates or programs are missing";
            foreach (var (reference, t) in _catalog.Terraforms)
            {
                var entry = Content.Templates.Get(t.Name)!;
                var program = Abilities.Programs.IdOf(entry.Get("Impact.program").Guid);
                var ranges = Abilities.Programs.Variables(program).Where(v => v.Type == BlastRules.FloatType && v.ConfigId != 0).ToArray();
                if (ranges.Length != 1) throw new InvalidOperationException($"{t.Name}: no unique radius config");
                var radius = (float)entry.GetNumber($"ImpactConfiguration.configValues.0x{ranges[0].ConfigId:x8}");
                if (!ValidFootprint(default, radius) || radius > BlastRules.MaxRange) throw new InvalidOperationException($"{t.Name}: unsupported radius");
                _templates.Add(reference, (program, radius));
            }
            foreach (var (program, _) in _catalog.Spawners)
                Attach(Abilities.Programs.IdOf(program), "spawnEntity", NativeStage.After, OnSpawn);
            // Every terraforming program, not just the five that earn loot. Pickaxes use a connected player argument.
            Attach(0, "terraforming", NativeStage.Before, OnBeforeTerraforming);
            Attach(0, "terraforming", NativeStage.After, OnAfterTerraforming);
            _subscriptions.Add(Events.On<BuildEditingEvent>(e => Edited(e.Box)));
            _subscriptions.Add(Events.On<BuildEvent>(Built));
#pragma warning restore KILN121
            _taking = Ready();
            return $"blast mining: observing {_catalog.Programs.Count} blast programs and {_catalog.Spawners.Count} explosions; vanilla digs are untouched";
        }
        catch (Exception e) { Stop(); return $"blast mining: off in this world: {e.Message}"; }
    }

    private void Attach(uint program, string native, NativeStage stage, NativeWrapHandler handler)
    {
#pragma warning disable KILN121 // Start checks the capability; its catch disposes a partial setup
        var result = Abilities.Natives.Attach(program, native, stage, handler, priority: int.MinValue);
#pragma warning restore KILN121
        if (!result.Ok || result.Handle is null) throw new InvalidOperationException($"{native} {stage}: {result.Reason}");
        _handles.Add(result.Handle);
    }

    public void Stop()
    {
        _taking = false; _session++;
        foreach (var h in _handles) { try { h.Dispose(); } catch (Exception) { } }
        _handles.Clear();
        foreach (var s in _subscriptions) s.Dispose();
        _subscriptions.Clear();
        lock (_gate) { _observations.Clear(); _edits.Clear(); _sequence = _unknown = 0; }
        _stepBuf.Clear();
        _afterBuf.Clear();
        _carry.Clear(); _templates.Clear(); _catalog = null; _players = [];
    }

    public string States() => _handles.Count == 0 ? "none" : string.Join(", ", _handles.GroupBy(h => h.State).Select(g => $"{g.Key.ToString().ToLowerInvariant()} {g.Count()}"));
    public static string EcsState() => Capabilities.Get("abilities.natives.ecs").State.ToString().ToLowerInvariant();
    private bool Ready()
    {
        if (_world.MaterialsMissing() is { } why)
        {
            if (!_materialsSaid) { _materialsSaid = true; _line($"blast mining: waiting for the game's material table ({why}); vanilla digs are untouched"); }
            return false;
        }
        return true;
    }
    private static bool ValidFootprint(WorldPosition at, double half) => double.IsFinite(at.X) && double.IsFinite(at.Y) && double.IsFinite(at.Z) && double.IsFinite(half) && half > 0 && half <= 256;
    private static bool Near(WorldPosition a, WorldPosition b) => Math.Abs(a.X - b.X) < .0625 && Math.Abs(a.Y - b.Y) < .0625 && Math.Abs(a.Z - b.Z) < .0625;

    [StructLayout(LayoutKind.Sequential, Size = BlastRules.TransformSize)]
    private struct RawTransform
    {
        public long X, Y, Z;
        public float Qx, Qy, Qz, Qw, ScaleX, ScaleY, ScaleZ;
    }
    [StructLayout(LayoutKind.Sequential, Size = BlastDamage.Size)] private struct RawDamage { public int A, B, C, D, E; }
    private void OnSpawn(ref NativeCall call)
    {
        if (!_taking || _players.Length == 0 || call.ResultValue == 0) return;
        try
        {
            if (call.ArgCount < BlastRules.SpawnMinArgs || !call.IsConnected(BlastRules.SpawnArgTemplate) || call.VariableType(BlastRules.SpawnArgTemplate) != BlastRules.TemplateType) return;
            var reference = call.GetU32(BlastRules.SpawnArgTemplate);
            if (!_templates.TryGetValue(reference, out var data) || _catalog is null) return;
            var player = ImpactNativeAccess.Context(ref call).Root;
            if (player.IsNone || Array.IndexOf(_players, player.Value) < 0) return;
            ref var t = ref ImpactNativeAccess.Ref<RawTransform>(ref call, BlastRules.SpawnArgTransform, BlastRules.TransformType);
            var template = _catalog.Terraforms[reference];
            Offer(new BlastShot(player, BlastRules.PositionOf(t.X, t.Y, t.Z), data.Radius, default, reference, false, template.Template, template.Name), data.Program);
        }
        catch (Exception) { Interlocked.Increment(ref _faults); }
    }

    private BlastDigCall ReadCall(ref NativeCall call)
    {
        if (call.ArgCount < BlastRules.MinArgs || !call.IsConnected(BlastRules.ArgRange) || call.VariableType(BlastRules.ArgRange) != BlastRules.FloatType)
            throw new InvalidOperationException("unreadable terraform arguments");
        ref var t = ref ImpactNativeAccess.Ref<RawTransform>(ref call, BlastRules.ArgTransform, BlastRules.TransformType);
        ref var d = ref ImpactNativeAccess.Ref<RawDamage>(ref call, BlastRules.ArgDamage, BlastRules.DamageType);
        var type = ImpactNativeAccess.Ref<byte>(ref call, BlastRules.ArgType, BlastRules.TerraformingTypeType);
        var hasRoot = call.IsConnected(BlastRules.ArgRoot);
        uint player = hasRoot ? call.GetU32(BlastRules.ArgRoot) : 0;
        if (!hasRoot && ImpactNativeAccess.Context(ref call).TryRead<Ecs.ImpactHierarchy>(call.Self, out var h)) player = h.permissionCheckId;
        return new(call.ImpactId, call.Self.Value, call.Site, call.ProgramId, BlastRules.PositionOf(t.X, t.Y, t.Z),
            call.GetFloat(BlastRules.ArgRange), new(d.A, d.B, d.C, d.D, d.E), player, hasRoot, type, call.Decided,
            t.ScaleX == 1f && t.ScaleY == 1f && t.ScaleZ == 1f);
    }
    private void OnBeforeTerraforming(ref NativeCall call)
    {
        lock (_gate) if (_observations.Count == 0) return;
        try { BeforeDig(ReadCall(ref call)); }
        catch (Exception) { UnknownEdit(); Interlocked.Increment(ref _faults); }
    }
    private void OnAfterTerraforming(ref NativeCall call)
    {
        lock (_gate) if (_observations.Count == 0) return;
        try { AfterDig(ReadCall(ref call)); }
        catch (Exception) { UnknownEdit(); Interlocked.Increment(ref _faults); }
    }
}

internal sealed class KilnBlastWorld : IBlastWorld
{
    private const string Tag = "kiln-auto-loot-blast";
    private VoxelMaterialCatalog? _materials;
#pragma warning disable KILN121 // all callers catch loss of these optional services and simply skip credit
    public CellBox BoxAround(WorldPosition at, double half) => Build.BoxAround(at, half, half, half);
    public Voxel[]? Read(CellBox box) => Build.TryRead(box, out var cells) ? cells : null;
    public Guid? TemplateOf(EntityId entity) => Spawn.Inspect(entity)?.Template;
    public BlastPlayerSession? Session(EntityId player) => Kiln.Players.Find(player) is { State: PlayerState.InGame } p ? new(p.Handle, p.JoinedStep) : null;
#pragma warning restore KILN121
    public string? MaterialsMissing()
    {
        if (!Capabilities.Is("kiln.build")) return Capabilities.Why("kiln.build");
        if (_materials is { Available: true }) return null;
        try { _materials = Content.TryGetVoxelMaterials("en-us"); }
        catch (Exception e) { return e.Message; }
        return _materials is { Available: true } ? null : _materials?.Reason ?? "being read";
    }
    public (uint Item, int CellsPerItem)? Yield(byte material) => _materials?.Get(material) is { LootItem.IsNone: false, ExchangeRate: > 0 } m ? (m.LootItem.Value, m.ExchangeRate!.Value) : null;
    public void Give(EntityId player, uint item, int count, Action<int> given) => _ = GiveAsync(player, item, count, given);
    private static async Task GiveAsync(EntityId player, uint item, int count, Action<int> given)
    {
        var got = 0;
        try { got = (await Kiln.Items.Give(player, new ItemId(item), count, null, GiveOptions.Notify)).Done; } catch (Exception) { }
        given(got);
    }
    public bool Drop(uint item, int count, WorldPosition at)
    {
        if (!Capabilities.Is("spawn.world")) return false;
        while (count > 0)
        {
            var n = Math.Min(count, 65535);
            var task = Spawn.Item(item, n, at, options: new SpawnOptions { Flags = SpawnFlags.NoTrack, Tag = Tag });
            if (task.IsFaulted || task.Result.IsNone) return false;
            count -= n;
        }
        return true;
    }
}
