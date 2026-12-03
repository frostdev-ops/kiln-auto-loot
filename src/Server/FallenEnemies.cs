// SPDX-License-Identifier: MIT
// Where enemies fell, for "Loot corpses only": the loop notes every dead enemy and enemy corpse it looks at (its place,
// and whether it is a boss or mini boss, an elite or a plain one: LootRules.CorpseKind), and a pickup that other things
// drop too (a generic drop: TemplateFlags.MaybeFromEnemy) counts as that enemy's drop when it lies near one. The game
// spawns such a drop where the enemy died and throws it a few meters (ResourceNodePickupDrops: up to 4 m out, 4 m/s),
// so NearMeters is a little more than that. A place is kept MemoryMs after the loop last saw its corpse, so the drops
// stay the enemy's after the corpse is emptied and gone. Pure (no Kiln calls); tick thread.
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

internal sealed class FallenEnemies
{
    /// <summary>How far from where an enemy fell its drops count as its own, in meters.</summary>
    public const double NearMeters = 8;

    /// <summary>How long a place is kept after the loop last saw the dead enemy or its corpse there.</summary>
    public const long MemoryMs = 120_000;

    /// <summary>At most this many places (the oldest go first).</summary>
    public const int MaxPlaces = 512;

    private readonly Dictionary<ulong, (WorldPosition At, long SeenMs, DropSource Kind)> _places = new();

    public int Count => _places.Count;

    /// <summary>A dead enemy or an enemy's corpse (by its loop key) lies at <paramref name="at"/> now;
    /// <paramref name="kind"/>: whose (LootRules.CorpseKind: <see cref="DropSource.Boss"/>, <see cref="DropSource.Elite"/>
    /// or <see cref="DropSource.Enemy"/>).</summary>
    public void Seen(ulong key, WorldPosition at, DropSource kind, long nowMs)
    {
        if (!_places.ContainsKey(key) && _places.Count >= MaxPlaces)
        {
            var oldest = _places.MinBy(p => p.Value.SeenMs).Key;
            _places.Remove(oldest);
        }
        _places[key] = (at, nowMs, kind);
    }

    /// <summary>Drops the places not seen for <see cref="MemoryMs"/>.</summary>
    public void Forget(long nowMs)
    {
        List<ulong>? gone = null;
        foreach (var (key, place) in _places)
            if (nowMs - place.SeenMs > MemoryMs) (gone ??= []).Add(key);
        if (gone is not null) foreach (var key in gone) _places.Remove(key);
    }

    public void Clear() => _places.Clear();

    /// <summary>Whose drop a pickup at <paramref name="at"/> is: the nearest place within <see cref="NearMeters"/> where
    /// an enemy fell decides, with the kind it was seen with (<see cref="DropSource.Boss"/> for a boss or mini boss,
    /// <see cref="DropSource.Elite"/> for an elite, else <see cref="DropSource.Enemy"/>); <see cref="DropSource.None"/>
    /// when no enemy fell that near.</summary>
    public DropSource Near(WorldPosition at)
    {
        var found = DropSource.None;
        var nearest = double.MaxValue;
        foreach (var place in _places.Values)
        {
            var d = place.At.DistanceTo(at);
            if (d > NearMeters || d >= nearest) continue;
            nearest = d;
            found = place.Kind;
        }
        return found;
    }
}
