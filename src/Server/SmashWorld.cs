// SPDX-License-Identifier: MIT
// The game calls of smashing, behind an interface so tests/Offline can drive Smash.Run with a fake.
// KilnSmashWorld is the real one: World.Find + Nearby.Within + Spawn.Inspect, the player's states
// (PlayerStates), who placed a prop (Build.Prop, 0.2.17) and the hit (SmashHit). Every call is [ServerOnly] [TickThreadOnly].
using Kiln;

namespace KilnAutoLoot.Server;

/// <summary>A candidate's template and position; <paramref name="Serial"/> tells a reused entity id apart.</summary>
internal readonly record struct SmashTarget(EntityId Entity, Guid Template, ulong Serial, WorldPosition Position, long Stamp = 0);

internal interface ISmashWorld
{
    /// <summary>Every entity with a component all smash targets have (Destructible): one map pass, shared by all players.</summary>
    IReadOnlyList<EntityId> Candidates();
    IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius);
    SmashTarget? Inspect(EntityId entity);
    /// <summary>SpawnTime: distinguishes game-spawned entities (whose Kiln serial is zero) under reused ids.</summary>
    long SpawnStamp(EntityId entity);
    /// <summary>World.Position: where a target already inspected is now; null when it is gone.</summary>
    WorldPosition? PositionOf(EntityId entity);
    /// <summary>Reads the entity's position without boxing into a nullable when present.</summary>
    bool TryGetPosition(EntityId entity, out WorldPosition position)
    {
        if (PositionOf(entity) is { } p) { position = p; return true; }
        position = default;
        return false;
    }
    bool InSaveZone(EntityId player);
    bool NearBuildZone(EntityId player);
    /// <summary>True when <paramref name="at"/> lies inside an active player Flame Altar build zone (abandoned altars
    /// left out).</summary>
    bool InAltarBase(WorldPosition at) => false;
    /// <summary>One smash hit from <paramref name="player"/> on the target (fire and forget).</summary>
    void Hit(EntityId player, in SmashTarget target, SmashKind kind);
    /// <summary>The server can check line of sight (capability queries.line_of_sight).</summary>
    bool SightAvailable { get; }
    /// <summary>Queries.VoxelLineOfSight from the player's eye to the point <paramref name="toHeight"/> metres above the
    /// target's origin; where Kiln sees doors (0.2.22), a closed door on the line hides it.</summary>
    Sight LineOfSight(EntityId player, EntityId target, double toHeight);
    /// <summary>Why the last <see cref="LineOfSight"/> that answered Unknown had no answer (the check's own reason:
    /// NotLoaded, OutOfGrid, ...); null when not known.</summary>
    string? LastSightRefusal => null;
    /// <summary>Who placed the target (0.2.17): a player (the game's UsedItem component) or the world. Unknown when the
    /// server cannot tell (no kiln.build): the template decides then, as in 0.2.16.</summary>
    PropOrigin Origin(EntityId entity) => PropOrigin.Unknown;
}

internal sealed class KilnSmashWorld(AltarZones? altars = null) : ISmashWorld
{
    private readonly AltarZones _altars = altars ?? new AltarZones();
    /// <summary>The run-time component smash targets carry. The template's keen::ecs::Destructible would be the natural test, but
    /// that one (and MiningNode) is template data only: World.Find("Destructible") finds nothing on a running server
    /// (lab 2026-11-14). CheckPlayerInRange is on 1236 of the 1241 smash.txt templates and on a spawned barrel, tree and
    /// hive in the lab; RandomLootOnDestroy is a run-time component too (the barrel had it) and adds what has random loot.</summary>
    public const string TargetComponent = "CheckPlayerInRange";
    public const string ExtraComponent = "RandomLootOnDestroy";

    // the union of the two lists, kept from run to run (0.2.22: a new set and array each time); Smash keeps the
    // answer only until its next Candidates call, and Within copies what it keeps
    private readonly HashSet<EntityId> _union = [];
    private readonly List<EntityId> _all = [];

    public IReadOnlyList<EntityId> Candidates()
    {
        var main = World.Find(TargetComponent);
        var extra = World.Find(ExtraComponent);
        if (extra.Count == 0) return main;
        _union.Clear();
        _all.Clear();
        foreach (var e in main)
            if (_union.Add(e)) _all.Add(e);
        foreach (var e in extra)
            if (_union.Add(e)) _all.Add(e);
        return _all;
    }

    public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) =>
        Nearby.Within(candidates, at, radius);

    public SmashTarget? Inspect(EntityId entity)
    {
        if (!Capabilities.Is("kiln.spawn")) return null;
        return Spawn.Inspect(entity) is { Template: { } template } info
            ? new SmashTarget(entity, template, info.Serial, info.Position, SpawnStamp(entity))
            : null;
    }

    public long SpawnStamp(EntityId entity) => World.TryRead<long>(entity, "SpawnTime", out var stamp) ? stamp : 0;

    public WorldPosition? PositionOf(EntityId entity) => World.Position(entity);

    public bool TryGetPosition(EntityId entity, out WorldPosition position) => World.TryGetPosition(entity, out position);

    // the two player states smashing tests: in a save zone (nothing at all) and near a build zone
    public bool InSaveZone(EntityId player) => PlayerStates.Is(player, PlayerStateId.InSaveZone);
    public bool NearBuildZone(EntityId player) => PlayerStates.Is(player, PlayerStateId.IsNearBuildingZone);
    public bool InAltarBase(WorldPosition at) => _altars.Contains(at);

    public void Hit(EntityId player, in SmashTarget target, SmashKind kind) => SmashHit.Hit(player, target, kind);

    public bool SightAvailable => Capabilities.Is("queries.line_of_sight");

    /// <summary>The game's own component on what a player built (UsedItem, docs/re/build.md §6 in Kiln); the world's
    /// props never carry it.</summary>
    public const string PlacedComponent = "UsedItem";

    /// <summary>kiln.build's Build.Prop (Kiln 0.2.0-dev.31.35): Flags has Placed when the prop carries UsedItem with an
    /// item. A prop that also has the component by kiln.world's own read counts as placed too (a second look in the safe
    /// direction). Unknown without kiln.build or kiln.world (the template decides then, as in 0.2.16); Unsure when
    /// Build.Prop has no answer for the entity or throws (a buildable-looking template then stays).</summary>
    public PropOrigin Origin(EntityId entity)
    {
        if (!Capabilities.Is("kiln.build") || !Capabilities.Is("kiln.world")) return PropOrigin.Unknown;
        try
        {
            if (Build.Prop(entity) is not { } prop) return PropOrigin.Unsure;
            if ((prop.Flags & PropFlags.Placed) != 0 || World.Has(entity, PlacedComponent)) return PropOrigin.Placed;
            return PropOrigin.World;
        }
        catch (Exception e) when (e is KilnUnavailableException or BuildException or InvalidOperationException)
        {
            return PropOrigin.Unsure;
        }
    }

#pragma warning disable KILN121 // checked in SightAvailable, which Smash asks first
    // per height, voxels only and (0.2.22, Kiln 0.2.0-dev.32.12) also seeing doors
    private static readonly Dictionary<(double, bool), VoxelSightOptions> SightTo = new();

    public Sight LineOfSight(EntityId player, EntityId target, double toHeight)
    {
        var doors = DoorSight.Available;   // read for each check: a closed door hides a prop behind it
        if (!SightTo.TryGetValue((toHeight, doors), out var options))
        {
            options = new VoxelSightOptions { ToOffset = new WorldPosition(0, toHeight, 0) };
            SightTo[(toHeight, doors)] = options = doors ? DoorSight.With(options) ?? options : options;
        }
        var r = Queries.VoxelLineOfSight(player, target, options);
        if (r is { Ok: true }) return r.Visible ? Sight.Visible : Sight.Hidden;
        if (KilnGame.AskNextStep(r?.Reason)) return Sight.Later;
        LastSightRefusal = r?.Reason;
        return Sight.Unknown;
    }

    public string? LastSightRefusal { get; private set; }
#pragma warning restore KILN121
}
