// SPDX-License-Identifier: MIT
// 0.2.30: what "Trees with skipped items: Cut down" holds stays where it fell. 0.2.29 refused the game's collection of a
// held drop (PickupHold, LootServer.OnLoot), but the refusal does not stop the pull (static reading of client 27093864 and
// server 27094742, the same code in both):
// - the player's action sequence (player_control_action_sequence, its area-loot step) tags a pickup within 1.75 m of a
//   player with the game's "auto-collect loose loot" option on (3.5 m with the area-loot key held): it adds AreaLoot
//   {playerEntityId}, Velocity, Gravity and MovementCollider and takes Friction and AttachToSurfaceIsSleeping off. Its
//   first test on each pickup is AreaLootOverride.exclude: set, and the pickup is neither tagged nor collected. Within
//   0.5 m it sends the LootInteractionEvent 0.2.29 refuses; nothing takes the tag off then.
// - area_loot pulls every tagged pickup toward AreaLoot.playerEntityId each step (its Velocity). Only its release takes
//   the tag off and puts Friction back: when that entity has no Actor, PlayerInput or PlayerState, or the pickup is out of
//   reach or sight.
// So a refused drop stayed tagged and followed its player around: the pile of logs at their feet (IamSky009, 2026-12-04).
// Now, each tick before the step, for each pickup tagged for a player the choice is in effect for, whose filter leaves
// its item (PickupHold.Leaves):
// - the tag is pointed at the pickup itself (World.WriteRaw, read in the coming step and neither saved nor sent: an
//   entity without the player components), so area_loot's own release takes it off in that step instead of pulling;
// - AreaLootOverride {exclude = 1} is added by the mod's system program (kiln.programs.json; at the end of the step), so
//   the action sequence leaves the pickup alone from then on: no tag, no pull, no collection. Taking it by hand (E) and
//   Auto Loot's own takes never read it (area_loot and the action sequence are the only programs that read the area-loot
//   components).
// Only pickups the game never saves (DoNotSave: the tree drops' templates carry it), so nothing added reaches a save, and
// only ones without an AreaLootOverride of their own (the game gives corpse loot one). The override is the pickup's, not
// the player's: while it is set, nobody's auto-collect takes the pickup. So it is set only while the player it was set
// for keeps it: cleared in place (World.WriteRaw exclude = 0) when their filter no longer leaves the item (the choice went
// off for them, their filter changed, they left), when they are more than RestoreMeters from it, and when the mod unloads.
// A cleared override stays on the pickup (a component cannot be removed from the tick thread) and is set again the same
// way when the pickup is tagged for a player who holds it. If the program cannot run, nothing is pulled differently from
// 0.2.29.
// 0.2.31 (IamSky009, 2026-12-05, 0.2.30 hosted): skipped logs and stones still followed him. His counter log: the program
// ran every step (pullRuns=3434) and 2,706 of the game's collections of held items were refused (pickupHeld), yet not one
// pickup was kept (pullStopped=0, pullKept=0, pullAdded=0). So the scan never got as far as a drop it keeps, and the log
// could not say why: a scan that threw went to kiln.log only, and the gates left no count. Now:
// - every drop whose collection LootServer.OnLoot refused is looked at in the next step too (Refused): that drop is pulled
//   toward the player right then, so keeping it needs no world-wide scan. The scan still catches drops earlier (1.75 m);
//   one that only the refusal catches stays where it was refused, at the player's feet, and no longer follows them;
// - a scan that fails no longer ends the step: the asked drops are still looked at, and LootServer says the failure once
//   per world in kiln-auto-loot.log (QueryError);
// - each gate counts what it leaves (Skips: the counter log's pullSkips=), so the next log says which gate it is;
// - never saved: Kiln's template flag, or the game's own template data (DoNotSave among its components, the data Auto
//   Loot reads at the start: NeverSavedTemplates), so an unknown Kiln flag no longer fails a DoNotSave template closed.
// Tick thread, except NextAdd/Full/Run (the program's worker, one call per step).
using System.Collections.Concurrent;
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

internal sealed class PullHold
{
    /// <summary>The game reads and writes PullHold needs; <see cref="KilnPullWorld"/> is the real one.</summary>
    internal interface IWorld
    {
        /// <summary>Every pickup the game pulls now (a reusable AreaLoot query buffer).</summary>
        ReadOnlySpan<EntityId> Pulled();

        /// <summary>The entity <paramref name="drop"/> is pulled toward (AreaLoot.playerEntityId).</summary>
        bool TryPuller(EntityId drop, out EntityId player);

        /// <summary>SpawnTime, 0 when none (gone): ids are reused, a stamp tells one entity from the next.</summary>
        long Stamp(EntityId entity);

        /// <summary>Its template is known never to be saved (DoNotSave; unknown fails closed).</summary>
        bool NeverSaved(EntityId drop);

        /// <summary>It carries an AreaLootOverride (its own, or one we added).</summary>
        bool HasOverride(EntityId drop);

        /// <summary>Points the drop's tag at the drop itself: area_loot releases it in the coming step. False: no tag.</summary>
        bool Release(EntityId drop);

        /// <summary>Sets AreaLootOverride.exclude in place. False: the drop has no override (not added yet, or gone).</summary>
        bool SetExclude(EntityId drop, bool exclude);

        bool TryPosition(EntityId entity, out WorldPosition at);
    }

    /// <summary>The system program in kiln.programs.json.</summary>
    public const string ProgramKey = "kiln_auto_loot_pulls";

    public const string OverrideComponent = "AreaLootOverride";

    /// <summary>Farther than this from the player it was set for, a pickup's override is cleared: twice the game's reach
    /// with the area-loot key (3.5 m), so it is not cleared and set again at the edge of that reach.</summary>
    public const double RestoreMeters = 7.0;

    /// <summary>How often the kept pickups are looked at again (a changed filter, the player walked off, the pickup gone).</summary>
    public const long RestoreEveryMs = 1000;

    private static readonly byte[] Exclude = [1];

    private sealed class Kept
    {
        public EntityId Player;   // the player it was last set for
        public long Stamp;
        public uint Item;
        public bool Excluded;     // set now, or added and not landed yet
    }

    /// <summary>At most this many refused drops wait for the next step (the game asks once a step per player).</summary>
    public const int MaxAsked = 256;

    private readonly Dictionary<EntityId, Kept> _kept = new();
    private readonly List<EntityId> _gone = [];
    private readonly HashSet<EntityId> _asked = new(MaxAsked);   // refused since the last step (Refused)
    private readonly ConcurrentQueue<(EntityId Drop, long Stamp, int Gen)> _adds = new();
    private int _gen;                                   // a world's stop or the mod's unload: older adds are dropped
    private (EntityId Drop, long Stamp, int Gen) _last, _carry; // the worker's: last add, and one to retry first
    private bool _carrying;
    private volatile string? _fault;
    private long _runs, _added;
    private long _nextRestore;

    /// <summary>Pickups kept from their pull since the world started (each time one was set).</summary>
    public long Stopped { get; private set; }

    /// <summary>Times a kept pickup was tagged again before its override landed, and released again.</summary>
    public long Again { get; private set; }

    /// <summary>Overrides cleared again (the player's filter takes the item now, or they walked off or left).</summary>
    public long Restored { get; private set; }

    /// <summary>Refused drops handed over to be looked at in the next step (each once a step).</summary>
    public long Asked { get; private set; }

    /// <summary>Tagged or refused drops looked at, step by step (the same drop again each step while it is tagged).</summary>
    public long Looks { get; private set; }

    /// <summary>What each gate left to the game, in looks (the counter log's pullSkips=, in this order).</summary>
    public (long Untagged, long NoStamp, long Others, long Taken, long Saved, long Own, long NoRelease) Skips =>
        (_untagged, _noStamp, _others, _taken, _saved, _own, _noRelease);

    private long _untagged, _noStamp, _others, _taken, _saved, _own, _noRelease;

    /// <summary>Scans of the world for tagged drops that failed (the asked drops were still looked at).</summary>
    public long QueryFailures { get; private set; }

    /// <summary>Why the first failed scan of this world failed, or null.</summary>
    public string? QueryError { get; private set; }

    /// <summary>Pickups with an override of ours, set or cleared.</summary>
    public int Count => _kept.Count;

    /// <summary>Overrides the program added (any thread).</summary>
    public long Added => Interlocked.Read(ref _added);

    /// <summary>Steps the program ran (any thread).</summary>
    public long Runs => Interlocked.Read(ref _runs);

    /// <summary>Why the program stopped adding overrides (it threw), or null. No new pickup is kept after it.</summary>
    public string? Fault => _fault;

    /// <summary>Whether an override of ours is set on <paramref name="drop"/> now (or on its way).</summary>
    public bool Keeps(EntityId drop) => _kept.TryGetValue(drop, out var k) && k.Excluded;

    /// <summary>Once per tick, before the step, while the program is bound: keeps the pickups tagged for players the
    /// choice is in effect for from their pull, and (every <see cref="RestoreEveryMs"/>) clears what is no longer held.
    /// <paramref name="itemOf"/> is the item of a pickup as a take by hand reads it (LootLoop.HandPickupItem).</summary>
    public void Step(IWorld world, PickupHold hold, Func<EntityId, uint?> itemOf, long nowMs)
    {
        try
        {
            if (_fault is null && hold.Any) StopPulls(world, hold, itemOf);
        }
        finally
        {
            _asked.Clear();
            // A failed scan must not keep an existing override set after its player walks away.
            if (_kept.Count > 0 && nowMs >= _nextRestore)
            {
                _nextRestore = nowMs + RestoreEveryMs;
                Restore(world, hold);
            }
        }
    }

    /// <summary>LootServer.OnLoot refused the game's collection of <paramref name="drop"/> for a player who holds its item
    /// (0.2.31): the game pulls it toward that player now. It is looked at in the next step whether or not the scan finds
    /// it. Tick thread; no allocation once warm.</summary>
    public void Refused(EntityId drop)
    {
        if (drop.IsNone || _fault is not null || _asked.Count >= MaxAsked) return;
        if (_asked.Add(drop)) Asked++;
    }

    private void StopPulls(IWorld world, PickupHold hold, Func<EntityId, uint?> itemOf)
    {
        try
        {
            foreach (var drop in world.Pulled()) Look(world, hold, itemOf, drop);
        }
        catch (Exception e)
        {
            // A failed query or a failed read of a scanned drop must not discard the hand-offs below.
            QueryFailures++;
            QueryError ??= e.Message;
        }
        // A drop the scan found was handled above: its tag names itself now, and a second look leaves it.
        // Finish the other hand-offs even if one drop cannot be read, then let LootServer rate-limit that error.
        Exception? failed = null;
        foreach (var drop in _asked)
        {
            try { Look(world, hold, itemOf, drop); }
            catch (Exception e) { failed ??= e; }
        }
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed);
    }

    private void Look(IWorld world, PickupHold hold, Func<EntityId, uint?> itemOf, EntityId drop)
    {
        Looks++;
        if (!world.TryPuller(drop, out var player) || player.IsNone)
        {
            _untagged++;
            return;
        }
        if (player == drop) return;   // released already: area_loot takes the tag off in the coming step
        var stamp = world.Stamp(drop);
        if (stamp == 0)
        {
            _noStamp++;
            return;
        }
        if (_kept.TryGetValue(drop, out var k) && k.Stamp != stamp)
        {
            _kept.Remove(drop);   // the id is another entity's now
            k = null;
        }
        if (k is { Excluded: true })
        {
            // tagged again before the override landed (it lands at the end of the step after the release)
            if (world.Release(drop)) Again++;
            return;
        }
        if (!hold.Covers(player))
        {
            _others++;
            return;
        }
        var item = k?.Item ?? ItemOf(itemOf, drop);
        WorldPosition? at = hold.MayAllowInBase(player, item) && world.TryPosition(drop, out var pos) ? pos : null;
        if (!hold.Leaves(player, item, at))
        {
            _taken++;
            return;
        }
        if (k is null)
        {
            if (!world.NeverSaved(drop))
            {
                _saved++;
                return;
            }
            if (world.HasOverride(drop))
            {
                _own++;
                return;
            }
            if (!world.Release(drop))
            {
                _noRelease++;
                return;
            }
            _adds.Enqueue((drop, stamp, Volatile.Read(ref _gen)));
            _kept[drop] = new Kept { Player = player, Stamp = stamp, Item = item, Excluded = true };
        }
        else
        {
            // ours, cleared earlier: set it again (or add it again if it is not there)
            if (!world.Release(drop))
            {
                _noRelease++;
                return;
            }
            if (!world.SetExclude(drop, true)) _adds.Enqueue((drop, stamp, Volatile.Read(ref _gen)));
            k.Player = player;
            k.Excluded = true;
        }
        Stopped++;
    }

    /// <summary>The counter log's pull fields after pullRuns= (0.2.31).</summary>
    public string DiagText()
    {
        var s = Skips;
        return $"pullAsked={Asked} pullLooks={Looks} pullSkips={s.Untagged}/{s.NoStamp}/{s.Others}/{s.Taken}/{s.Saved}/{s.Own}/{s.NoRelease}" +
               $" pullQueryFails={QueryFailures}";
    }

    /// <summary>The templates the game's own data gives the DoNotSave component (Auto Loot reads every template's
    /// component names at the start: GameDataReader). The second source of <see cref="IWorld.NeverSaved"/>.</summary>
    public static HashSet<Guid> NeverSavedTemplates(GameFacts facts)
    {
        var set = new HashSet<Guid>();
        foreach (var t in facts.Templates)
            if (t.Has("DoNotSave")) set.Add(t.Guid);
        return set;
    }

    /// <summary>kiln-auto-loot.log, once per world: the scan for tagged drops failed (0.2.31).</summary>
    public static string QueryLine(string why) =>
        $"held drops: the search for drops the game pulls failed ({why}); drops whose collection is refused are still " +
        "kept where they are, at the player's feet";

    private static uint ItemOf(Func<EntityId, uint?> itemOf, EntityId drop)
    {
        try { return itemOf(drop) ?? 0; }
        catch (Exception) { return 0; }   // not known: the game pulls it as before
    }

    private void Restore(IWorld world, PickupHold hold)
    {
        foreach (var (drop, k) in _kept)
        {
            if (world.Stamp(drop) != k.Stamp)
            {
                _gone.Add(drop);   // gone (collected, despawned), or the id is another entity's now
                continue;
            }
            if (!k.Excluded || (Near(world, k.Player, drop, out var dropPos) && hold.Leaves(k.Player, k.Item, dropPos))) continue;
            if (world.SetExclude(drop, false))
            {
                k.Excluded = false;
                Restored++;
            }
            // false: the add has not landed yet; the next look clears it
        }
        foreach (var drop in _gone) _kept.Remove(drop);
        _gone.Clear();
    }

    private static bool Near(IWorld world, EntityId player, EntityId drop, out WorldPosition dropPos)
    {
        if (world.TryPosition(player, out var p) && world.TryPosition(drop, out dropPos))
            return p.DistanceTo(dropPos) <= RestoreMeters;
        dropPos = default;
        return false;
    }

    /// <summary>The mod unloads while the world may keep running: no more adds, and every override of ours is cleared
    /// (what the program already added has landed: the tick thread runs between steps).</summary>
    public void ReleaseAll(IWorld world)
    {
        Forget();
        foreach (var (drop, k) in _kept)
        {
            if (!k.Excluded || world.Stamp(drop) != k.Stamp) continue;
            if (world.SetExclude(drop, false)) Restored++;
        }
        _kept.Clear();
    }

    /// <summary>The world stops: every pickup goes with it.</summary>
    public void Clear()
    {
        Forget();
        _kept.Clear();
        _gone.Clear();
        _fault = null;
        _nextRestore = 0;
        Stopped = Again = Restored = 0;
        Asked = Looks = QueryFailures = 0;
        _untagged = _noStamp = _others = _taken = _saved = _own = _noRelease = 0;
        QueryError = null;
        Interlocked.Exchange(ref _runs, 0);
        Interlocked.Exchange(ref _added, 0);
    }

    private void Forget()
    {
        Interlocked.Increment(ref _gen);
        _adds.Clear();
        _asked.Clear();
    }

    // ---------------------------------------------------------------- the program's worker

    /// <summary>The worker: the next pickup to add the override to (the one the step's full buffer refused first), or
    /// false. Adds queued before a world's stop or the mod's unload are dropped.</summary>
    internal bool NextAdd(out EntityId drop, out long stamp)
    {
        var gen = Volatile.Read(ref _gen);
        while (true)
        {
            (EntityId Drop, long Stamp, int Gen) next;
            if (_carrying)
            {
                next = _carry;
                _carrying = false;
            }
            else if (!_adds.TryDequeue(out next))
            {
                drop = EntityId.None;
                stamp = 0;
                return false;
            }
            if (next.Gen != gen) continue;
            _last = next;
            drop = next.Drop;
            stamp = next.Stamp;
            return true;
        }
    }

    /// <summary>The worker: the add NextAdd handed out went in.</summary>
    internal void Done() => Interlocked.Increment(ref _added);

    /// <summary>The worker: the step's command buffer is full; the add NextAdd handed out goes first in the next step.</summary>
    internal void Full()
    {
        _carry = _last;
        _carrying = true;
    }

    /// <summary>The bound program (system, host only): once per step on a game worker. Never throws: the first exception
    /// stops the adds (<see cref="Fault"/>), and LootServer says so.</summary>
    public void Run(EcsProgramContext context)
    {
        Interlocked.Increment(ref _runs);
        if (_fault is not null) return;
        try
        {
            while (NextAdd(out var drop, out var stamp))
            {
                // A full command buffer can delay this for several steps. Never add to a reused id.
                if (!context.TryReadOther<long>(drop, "SpawnTime", out var current) || current != stamp) continue;
                if (!context.QueueAdd(drop, OverrideComponent, Exclude))
                {
                    Full();
                    break;
                }
                Done();
            }
        }
        catch (Exception e)
        {
            _fault = $"the mod's program could not add {OverrideComponent}: {e.Message}";
        }
    }

    /// <summary>kiln.log at a world's start, and when the program faults: whether held drops are kept from their pull here
    /// (<paramref name="why"/>: the reason they are not).</summary>
    public static string WorksLine(bool works, string? why) => works
        ? "held drops stay where they fall here: the game's auto-collect does not pull what \"Trees with skipped items: " +
          "Cut down\" keeps on the ground (E still takes it)"
        : $"held drops cannot be kept from their pull here ({why ?? "no reason given"}): with \"Trees with skipped items: Cut " +
          "down\", what is kept on the ground may still follow a player whose game collects loose loot by itself (it is " +
          "never collected; E takes it)";
}

/// <summary>The game's side of <see cref="PullHold"/>: World reads, and raw stores the game reads in the coming step.
/// LootServer binds the program only with kiln.world and world.ecs_read on and both components laid out as generated.</summary>
internal sealed class KilnPullWorld : PullHold.IWorld
{
    private const string Tag = "AreaLoot";

    // The game's own template data (0.2.31): null until it is read; the set is made once per read.
    private readonly Func<GameFacts?> _facts;
    private GameFacts? _factsSeen;
    private HashSet<Guid>? _neverSaved;

    /// <param name="facts">The game data Auto Loot read at the start (GameDataLoader.Facts by default).</param>
    public KilnPullWorld(Func<GameFacts?>? facts = null) => _facts = facts ?? (() => GameData.GameDataLoader.Facts);

    private readonly EntityQuery _query = new(WorldKind.Server, Tag);
    private ConcurrentEntity[] _refs = new ConcurrentEntity[128];
    private EntityId[] _ids = new EntityId[128];

#pragma warning disable KILN121 // LootServer checks kiln.world and world.ecs_read before it binds the program; it catches the rest
    public ReadOnlySpan<EntityId> Pulled()
    {
        // One complete walk, a retry to grow and one when the membership changed during the walk (as Kiln's own samples
        // do). No per-tick result array or interface enumerator.
        var status = ReadStatus.Ok;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var found = WorldConcurrent.Query(_query, _refs);
            status = found.Status;
            if (status == ReadStatus.TooSmall)
            {
                var size = Math.Max(found.Required, checked(_refs.Length * 2));
                _refs = new ConcurrentEntity[size];
                _ids = new EntityId[size];
                continue;
            }
            if (status == ReadStatus.Changed) continue;
            if (status != ReadStatus.Ok)
                throw new InvalidOperationException($"the held-drop query is {status}");
            for (var i = 0; i < found.Count; i++) _ids[i] = _refs[i].Id;
            return _ids.AsSpan(0, found.Count);
        }
        throw new InvalidOperationException($"the held-drop query is still {status} after 3 tries");
    }

    public bool TryPuller(EntityId drop, out EntityId player)
    {
        if (World.TryRead<uint>(drop, Tag, out var id))
        {
            player = new EntityId(id);
            return true;
        }
        player = EntityId.None;
        return false;
    }

    public long Stamp(EntityId entity) => World.TryRead<long>(entity, "SpawnTime", out var t) ? t : 0;

    // Only a template guarantee qualifies (docs/re/spawn.md, Persistence), never a runtime tag: Kiln's template flag, or
    // (0.2.31) DoNotSave among the template's components in the game's own data. Unknown to both fails closed.
    public bool NeverSaved(EntityId drop) => Spawn.Inspect(drop)?.Template is { } template &&
        NeverSaved(Spawn.Template(template)?.NeverSaved, template);

    internal bool NeverSaved(bool? kiln, Guid template)
    {
        if (kiln == true) return true;
        var facts = _facts();
        if (facts is null) return false;
        if (!ReferenceEquals(facts, _factsSeen))
        {
            _neverSaved = PullHold.NeverSavedTemplates(facts);
            _factsSeen = facts;
        }
        return _neverSaved!.Contains(template);
    }

    public bool HasOverride(EntityId drop) => World.Has(drop, PullHold.OverrideComponent);

    public bool Release(EntityId drop) => World.WriteRaw(drop, Tag, 0, drop.Value);

    public bool SetExclude(EntityId drop, bool exclude) =>
        World.WriteRaw(drop, PullHold.OverrideComponent, 0, exclude ? (byte)1 : (byte)0);

    public bool TryPosition(EntityId entity, out WorldPosition at) => World.TryGetPosition(entity, out at);
#pragma warning restore KILN121
}
