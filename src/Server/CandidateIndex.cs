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
    private readonly List<(WorldPosition At, double Reach)> _reach = [];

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
        _reach.AddRange(players);
        Step();
    }

    public void Step()
    {
        Finds = Reads = Entities = 0;
        FindMicros = ReadMicros = SlowestFind = SlowestRead = 0;
    }

    public void Reset() => Begin([]);

    /// <summary>Bounded turns: one per Find and per position read, and one per <see cref="CheapTurn"/> candidates whose
    /// position this scan already read. The caller checks its deadline between turns.</summary>
    public IEnumerable<bool> Prepare(string component)
    {
        if (!_near.TryGetValue(component, out var found)) _near[component] = found = new Found();
        if (found.Ready) yield break;
        found.Ready = true;
        var near = found.Near;
        var t0 = micros();
        var ids = game.Find(component);
        var spent = micros() - t0;
        FindMicros += spent;
        SlowestFind = Math.Max(SlowestFind, spent);
        Finds++;
        Entities += ids.Count;
        yield return true;
        var cheap = 0;
        for (var i = 0; i < ids.Count; i++)
        {
            var id = ids[i];
            var read = false;
            if (!_positions.TryGetValue(id, out var at))
            {
                t0 = micros();
                at = game.PositionOf(id);
                spent = micros() - t0;
                ReadMicros += spent;
                SlowestRead = Math.Max(SlowestRead, spent);
                Reads++;
                _positions[id] = at;
                read = true;
            }
            if (at is { } p && InReach(p)) near.Add((id, p));
            if (read || ++cheap >= CheapTurn)
            {
                cheap = 0;
                yield return true;
            }
        }
    }

    private bool InReach(WorldPosition p)
    {
        foreach (var r in _reach)
            if (p.DistanceTo(r.At) <= r.Reach) return true;
        return false;
    }

    /// <summary>The candidates of <paramref name="component"/> within some player's reach (after its Prepare); a
    /// List, so a foreach over it allocates nothing.</summary>
    public List<(EntityId Id, WorldPosition At)> Near(string component) => _near[component].Near;
}
