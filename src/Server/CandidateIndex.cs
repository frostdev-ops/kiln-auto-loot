// SPDX-License-Identifier: MIT
// Candidate discovery for one scan, shared by all players. World.Find itself is indivisible in Kiln dev.30.6; each
// call, then each position read, is a separate preparation turn in LootLoop's step budget. Unlike a far-position
// cache, a fresh list/position snapshot every scan cannot miss a new corpse or an entity teleported/reused nearby.
// Only positions are shared between component lists, never decisions or visibility (which remain per player).
// 0.2.22: nothing is allocated per candidate (HTR 2026-12-02: a closure and a boxed enumerator per candidate came to
// about 1.3 MB a scan in a 12k-candidate world, at 10 scans a second the gen0 collections his fps showed), and the
// lists are kept from scan to scan. A candidate whose position is already read this scan is no turn of its own:
// a turn ends after each game call, or after CheapTurn candidates that needed none.
using Kiln;

namespace KilnAutoLoot.Server;

internal sealed class CandidateIndex(IGame game, Func<long> micros)
{
    /// <summary>Candidates looked at without a game call before the turn ends anyway (a few microseconds of work).</summary>
    public const int CheapTurn = 64;

    private sealed class Found
    {
        public readonly List<(EntityId Id, WorldPosition At)> Near = [];
        public bool Ready;
    }

    private readonly Dictionary<EntityId, WorldPosition?> _positions = new();
    private readonly Dictionary<string, Found> _near = new(StringComparer.Ordinal);
    private readonly List<(WorldPosition At, double ReachSq)> _reach = [];
    private Found? _prepFound;
    private IReadOnlyList<EntityId>? _prepIds;
    private int _prepIndex;
    private int _prepCheap;

    /// <summary>This step's World.Find calls and position reads, with their individual and total times.</summary>
    public int Finds, Reads, Entities;
    public long FindMicros, ReadMicros, SlowestFind, SlowestRead;

    /// <summary>Starts a scan: every list is found and every position read again. <paramref name="players"/> is
    /// copied.</summary>
    public void Begin(List<(WorldPosition At, double Reach)> players)
    {
        _positions.Clear();
        foreach (var found in _near.Values)
        {
            found.Near.Clear();
            found.Ready = false;
        }
        _reach.Clear();
        for (var i = 0; i < players.Count; i++)
        {
            var r = players[i].Reach + 1e-6;
            _reach.Add((players[i].At, r * r));
        }
        _prepFound = null;
        _prepIds = null;
        _prepIndex = _prepCheap = 0;
        Step();
    }

    public void Step()
    {
        Finds = Reads = Entities = 0;
        FindMicros = ReadMicros = SlowestFind = SlowestRead = 0;
    }

    public void Reset() => Begin([]);

    /// <summary>Begins preparing <paramref name="component"/> (runs World.Find = one bounded turn if not yet ready).
    /// Returns true if Find ran and <see cref="StepPrepare"/> should advance position reads.</summary>
    public bool StartPrepare(string component)
    {
        if (!_near.TryGetValue(component, out var found)) _near[component] = found = new Found();
        if (found.Ready) return false;
        found.Ready = true;
        var t0 = micros();
        var ids = game.Find(component);
        var spent = micros() - t0;
        FindMicros += spent;
        SlowestFind = Math.Max(SlowestFind, spent);
        Finds++;
        Entities += ids.Count;
        _prepFound = found;
        _prepIds = ids;
        _prepIndex = 0;
        _prepCheap = 0;
        return true;
    }

    /// <summary>Advances one bounded turn of position reads for the active component: returns after each fresh position
    /// read or <see cref="CheapTurn"/> cached reads. Returns true while more candidates remain, false when done.</summary>
    public bool StepPrepare()
    {
        var ids = _prepIds;
        var found = _prepFound;
        if (ids is null || found is null) return false;
        var near = found.Near;
        while (_prepIndex < ids.Count)
        {
            var id = ids[_prepIndex++];
            var read = false;
            if (!_positions.TryGetValue(id, out var at))
            {
                var t0 = micros();
                at = game.PositionOf(id);
                var spent = micros() - t0;
                ReadMicros += spent;
                SlowestRead = Math.Max(SlowestRead, spent);
                Reads++;
                _positions[id] = at;
                read = true;
            }
            if (at is { } p && InReach(p)) near.Add((id, p));
            if (read || ++_prepCheap >= CheapTurn)
            {
                _prepCheap = 0;
                return true;
            }
        }
        _prepIds = null;
        _prepFound = null;
        return false;
    }

    private bool InReach(WorldPosition p)
    {
        for (var i = 0; i < _reach.Count; i++)
        {
            var r = _reach[i];
            double dx = p.X - r.At.X, dy = p.Y - r.At.Y, dz = p.Z - r.At.Z;
            if (dx * dx + dy * dy + dz * dz <= r.ReachSq) return true;
        }
        return false;
    }

    /// <summary>The candidates of <paramref name="component"/> within some player's reach (after its Prepare); a
    /// List, so a foreach over it allocates nothing.</summary>
    public List<(EntityId Id, WorldPosition At)> Near(string component) => _near[component].Near;
}
