// SPDX-License-Identifier: MIT
// The real game layer: Kiln 0.2.0-dev.28 calls. Tick thread only; server world only.
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Kiln;
using KilnAutoLoot.Core;

// KILN121: LootServer checks the capabilities the loop needs before it starts (LootServer.Needed); the optional ones
// are checked here once per world.
#pragma warning disable KILN121

namespace KilnAutoLoot.Server;

internal sealed class KilnGame(Action<string> logOnce, AltarZones? altars = null) : IGame
{
    private readonly AltarZones _altars = altars ?? new AltarZones();
    private bool _sightUnknownLogged;
    private readonly bool _items = Capabilities.Is("kiln.items");
    private readonly bool _moves = Capabilities.Is("items.move");
    private readonly bool _combat = Capabilities.Is("kiln.combat");
    private readonly bool _sight = Capabilities.Is("queries.line_of_sight");
    private readonly List<GamePlayer> _playersBuf = [];
    private readonly List<KilnAutoLoot.Core.InventorySlotRead> _bagSlotsBuf = [];

    [StructLayout(LayoutKind.Sequential, Size = 16)]
    private struct Bytes16 { }

    [StructLayout(LayoutKind.Sequential, Size = 28)]
    private struct Bytes28 { }

    [StructLayout(LayoutKind.Sequential, Size = 32)]
    private struct Bytes32 { }

    [StructLayout(LayoutKind.Sequential, Size = 56)]
    private struct Bytes56 { }

    [StructLayout(LayoutKind.Sequential, Size = 104)]
    private struct Bytes104 { }

    public IReadOnlyList<GamePlayer> Players()
    {
        var all = Kiln.Players.All;
        _playersBuf.Clear();
        if (_playersBuf.Capacity < all.Count) _playersBuf.Capacity = all.Count;
        foreach (var p in all)
        {
            if (p.State != PlayerState.InGame || p.IsDead || p.Position is not { } at) continue;
            var ui = p.Is(PlayerStateId.InFullScreenUi) || p.Is(PlayerStateId.ClientUiIsInLootingMenu);
            var nearBase = p.IsInBase || p.Is(PlayerStateId.IsNearBuildingZone);
            // a user group without "access inventories" gets no prompt at a chest: no farm animal's produce either
            var inventories = !p.PermissionsKnown || p.Can(PlayerPermissions.AccessInventories);
            _playersBuf.Add(new GamePlayer(p.Entity, at, ui, nearBase, inventories));
        }
        return _playersBuf;
    }

    public IReadOnlyList<EntityId> Find(string component) => World.Find(component);

    public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) =>
        Nearby.Within(candidates, at, radius);

    public WorldPosition? PositionOf(EntityId entity) => World.Position(entity);

    public bool InAltarBase(WorldPosition at) => _altars.Contains(at);

    public Inspected? Inspect(EntityId entity) =>
        Spawn.Inspect(entity) is { } info ? new Inspected(info.Template, info.Serial) : null;

    public string? TemplateName(Guid template) => Spawn.Template(template)?.Name;

    public long SpawnStamp(EntityId entity) => World.TryRead<long>(entity, "SpawnTime", out var t) ? t : 0;

    // 0.2.18: the pickup component by name, its fields where this build's reflection puts them (Core/PickupLayout).
    // No typed Kiln.Game field: Enshrouded's update of 2026-12-01 removed Ecs.PickupItem.itemId, and Kiln refused 0.2.17.
    private PickupLayout? _pickup;
    private bool _pickupKnown;

    /// <summary>The build's pickup component, worked out once kiln.types answers (null: it has none Kiln can read).</summary>
    private PickupLayout? Pickup()
    {
        if (_pickupKnown) return _pickup;
        if (!GameTypes.Available) return null;   // asked again later: kiln.types is not up yet
        _pickupKnown = true;
        try
        {
            _pickup = PickupLayout.Resolve(Shape, out var why);
            logOnce(_pickup is { } l ? $"ground pickups: {l}" :
                $"ground pickups cannot be read on this game build ({why}): loose items are left to the game's own pickup");
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or KilnUnavailableException)
        {
            _pickup = null;
            logOnce($"ground pickups cannot be read on this game build ({e.GetType().Name}: {e.Message})");
        }
        return _pickup;
    }

    /// <summary>A struct of the game's reflection by qualified name, its fields with their sizes (null: none).</summary>
    private static TypeShape? Shape(string name)
    {
        if (GameTypes.Find(name) is not { } t) return null;
        t = t.Resolved;
        if (t.Kind != GameTypeKind.Struct) return null;
        var fields = new List<FieldShape>();
        foreach (var f in t.AllFields)
        {
            var ft = f.Type.Resolved;
            fields.Add(new FieldShape(f.Name, f.Offset, ft.Size, ft.QualifiedName));
        }
        return new TypeShape(t.QualifiedName, t.Size, fields);
    }

    public string PickupComponent => Pickup()?.Component ?? LootLoop.PickupComponent;

    public bool PickupItemFromTemplate => Pickup() is { ItemFromTemplate: true };

    public bool TryPickupItem(EntityId entity, out uint itemId) => ReadPickup(entity, out itemId, out _, out _);

    public GroundItem? PickupDetails(EntityId entity)
    {
        if (!ReadPickup(entity, out var item, out var amount, out var rarity)) return null;
        // a pickup the world placed (item id 0 on the newer builds): its amount and rarity are its template's, not known here
        if (item == 0 && PickupItemFromTemplate) return null;
        return new GroundItem(Math.Max(1, amount), rarity);
    }

    private bool ReadPickup(EntityId entity, out uint item, out int amount, out int rarity)
    {
        item = 0;
        amount = 0;
        rarity = -1;
        return Pickup() is { } l && ReadPickupWithLayout(entity, l, out item, out amount, out rarity);
    }

    /// <summary>Reads ground pickup fields directly onto the stack via <see cref="World.TryRead{T}"/> when the build's
    /// pickup component fits in a fixed stack buffer (avoiding World.ReadBytes's per-call byte[] allocation).</summary>
    internal static bool ReadPickupWithLayout(EntityId entity, PickupLayout l, out uint item, out int amount, out int rarity)
    {
        item = 0;
        amount = 0;
        rarity = -1;
        var need = Math.Max(l.ItemAt + 4, Math.Max(l.AmountAt + l.AmountSize, l.RarityAt + 1));
        if (need <= 8 && l.Size >= 8)
            return World.TryRead<ulong>(entity, l.Component, out var raw) &&
                   l.TryRead(MemoryMarshal.AsBytes(new ReadOnlySpan<ulong>(in raw)), out item, out amount, out rarity);
        if (need <= 16 && l.Size >= 16)
            return World.TryRead<Bytes16>(entity, l.Component, out var raw) &&
                   l.TryRead(MemoryMarshal.AsBytes(new ReadOnlySpan<Bytes16>(in raw)), out item, out amount, out rarity);
        if (need <= 28 && l.Size >= 28)
            return World.TryRead<Bytes28>(entity, l.Component, out var raw) &&
                   l.TryRead(MemoryMarshal.AsBytes(new ReadOnlySpan<Bytes28>(in raw)), out item, out amount, out rarity);
        if (need <= 32 && l.Size >= 32)
            return World.TryRead<Bytes32>(entity, l.Component, out var raw) &&
                   l.TryRead(MemoryMarshal.AsBytes(new ReadOnlySpan<Bytes32>(in raw)), out item, out amount, out rarity);
        return World.ReadBytes(entity, l.Component) is { } bytes && l.TryRead(bytes, out item, out amount, out rarity);
    }

    public bool HasInventory(EntityId entity) => Ecs.Has<Ecs.Inventory>(entity);

    // Reflected layouts for the plant double-yield guard: resolved once kiln.types answers, never pinning new
    // Kiln.Game typed fields.
    private readonly record struct DefaultInvLayout(int Size, int GuidAt);
    private readonly record struct DestroyOnLootLayout(int Size, int ActiveAt, int ShouldDestroyAt);
    private readonly record struct OfferAcceptLayout(int Size, int GuestAt, int OfferAt);

    private DefaultInvLayout? _defaultInv;
    private bool _defaultInvKnown;
    private DestroyOnLootLayout? _destroyOnLoot;
    private bool _destroyOnLootKnown;
    private OfferAcceptLayout? _offerAccept;
    private bool _offerAcceptKnown;

    private DefaultInvLayout? ResolveDefaultInv()
    {
        if (_defaultInvKnown) return _defaultInv;
        if (!GameTypes.Available) return null;
        _defaultInvKnown = true;
        try
        {
            if (GameTypes.Find("keen::ecs::DefaultInventory") is { } root &&
                ResolveOffset(root, "defaultInventory", 16, out var guidAt))
                _defaultInv = new DefaultInvLayout(root.Resolved.Size, guidAt);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or KilnUnavailableException)
        {
            _defaultInv = null;
        }
        return _defaultInv;
    }

    private DestroyOnLootLayout? ResolveDestroyOnLoot()
    {
        if (_destroyOnLootKnown) return _destroyOnLoot;
        if (!GameTypes.Available) return null;
        _destroyOnLootKnown = true;
        try
        {
            if (GameTypes.Find("keen::ecs::DestroyOnLoot") is { } root &&
                ResolveOffset(root, "isActive", 1, out var activeAt) &&
                ResolveOffset(root, "shouldDestroy", 1, out var shouldAt))
                _destroyOnLoot = new DestroyOnLootLayout(root.Resolved.Size, activeAt, shouldAt);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or KilnUnavailableException)
        {
            _destroyOnLoot = null;
        }
        return _destroyOnLoot;
    }

    private OfferAcceptLayout? ResolveOfferAccept()
    {
        if (_offerAcceptKnown) return _offerAccept;
        if (!GameTypes.Available) return null;
        _offerAcceptKnown = true;
        try
        {
            if (GameTypes.Find("keen::ecs::InteractionOfferRuntime") is { } root &&
                (ResolveOffset(root, "lastAcceptData.guestId.id", 4, out var guestAt) ||
                 ResolveOffset(root, "lastAcceptData.guestId", 4, out guestAt)) &&
                ResolveOffset(root, "lastAcceptData.offerId", 4, out var offerAt))
                _offerAccept = new OfferAcceptLayout(root.Resolved.Size, guestAt, offerAt);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or KilnUnavailableException)
        {
            _offerAccept = null;
        }
        return _offerAccept;
    }

    private static bool ResolveOffset(GameType root, string path, int expectedSize, out int offset)
    {
        offset = 0;
        var type = root.Resolved;
        if (type.Kind != GameTypeKind.Struct || type.Size <= 0) return false;
        var rootSize = type.Size;
        foreach (var part in path.Split('.'))
        {
            if (type.Kind != GameTypeKind.Struct) return false;
            var found = 0;
            var fieldOffset = 0;
            GameType? next = null;
            foreach (var f in type.AllFields)
            {
                if (f.Name != part) continue;
                found++;
                fieldOffset = f.Offset;
                next = f.Type.Resolved;
            }
            if (found != 1 || fieldOffset < 0 || next is null) return false;
            offset += fieldOffset;
            type = next;
        }
        return type.Size == expectedSize && offset + expectedSize <= rootSize;
    }

    private static bool IsNonZeroGuid(ReadOnlySpan<byte> bytes, int at) =>
        at >= 0 && at + 16 <= bytes.Length &&
        (BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(at, 8)) |
         BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(at + 8, 8))) != 0;

    public bool HasDefaultInventory(EntityId entity)
    {
        try
        {
            if (ResolveDefaultInv() is { } l)
            {
                var need = l.GuidAt + 16;
                if (need <= 16 && l.Size >= 16)
                    return World.TryRead<Bytes16>(entity, "DefaultInventory", out var raw) &&
                           IsNonZeroGuid(MemoryMarshal.AsBytes(new ReadOnlySpan<Bytes16>(in raw)), l.GuidAt);
                return World.ReadBytes(entity, "DefaultInventory") is { } bytes && IsNonZeroGuid(bytes, l.GuidAt);
            }
            return World.Has(entity, "DefaultInventory");
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    public TakenState LootTaken(EntityId entity)
    {
        try
        {
            if (World.Has(entity, "DestroyOnLootActivated")) return TakenState.Taken;
            if (ResolveDestroyOnLoot() is not { } l) return TakenState.Unknown;
            var need = Math.Max(l.ActiveAt, l.ShouldDestroyAt) + 1;
            if (need <= 104 && l.Size >= 104)
            {
                if (!World.TryRead<Bytes104>(entity, "DestroyOnLoot", out var raw)) return TakenState.Unknown;
                var span = MemoryMarshal.AsBytes(new ReadOnlySpan<Bytes104>(in raw));
                if (span[l.ShouldDestroyAt] != 0) return TakenState.Taken;
                return span[l.ActiveAt] != 0 ? TakenState.NotTaken : TakenState.Unknown;
            }
            if (World.ReadBytes(entity, "DestroyOnLoot") is not { } bytes || bytes.Length < need) return TakenState.Unknown;
            if (bytes[l.ShouldDestroyAt] != 0) return TakenState.Taken;
            return bytes[l.ActiveAt] != 0 ? TakenState.NotTaken : TakenState.Unknown;
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
        {
            return TakenState.Unknown;
        }
    }

    public Offer OfferOf(EntityId entity) =>
        Ecs.TryGet<Ecs.InteractionOfferRuntime>(entity, out var o)
            ? new Offer(true, Flag(o.isDisabled), o.offerId)
            : Offer.None;

    public bool TryOfferAccept(EntityId entity, out EntityId guest, out uint offerId)
    {
        guest = default;
        offerId = 0;
        try
        {
            if (ResolveOfferAccept() is not { } l) return false;
            var need = Math.Max(l.GuestAt, l.OfferAt) + 4;
            if (need <= 56 && l.Size >= 56)
            {
                if (!World.TryRead<Bytes56>(entity, "InteractionOfferRuntime", out var raw)) return false;
                var span = MemoryMarshal.AsBytes(new ReadOnlySpan<Bytes56>(in raw));
                guest = new EntityId(BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(l.GuestAt, 4)));
                offerId = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(l.OfferAt, 4));
                return true;
            }
            if (World.ReadBytes(entity, "InteractionOfferRuntime") is not { } bytes || bytes.Length < need) return false;
            guest = new EntityId(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(l.GuestAt, 4)));
            offerId = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(l.OfferAt, 4));
            return true;
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    public bool IsDead(EntityId entity) =>
        (_combat && Combat.GetHealth(entity) is { Dead: true }) || Ecs.Has<Ecs.DisableColliderModeChanges>(entity);

    public IReadOnlyList<ContainerSlot>? Slots(EntityId container)
    {
        if (!_items || Items.Read(container) is not { } inv) return null;
        var list = new List<ContainerSlot>();
        foreach (var s in inv.Slots)
            if (!s.IsEmpty && s.Count > 0)
                list.Add(new ContainerSlot(s.Slot.Value, s.Item.Value, s.Count, s.Rarity is { } r ? (int)r : -1));
        return list;
    }

    public int FreeSlots(EntityId player) => Bag(player)?.FreeSlots ?? -1;

    /// <summary>The backpack (0.2.13, Core/BackpackRead): the Generic inventories but the two action bars, which Kiln's
    /// Items.Move never fills and a player does not count as their bag.</summary>
    public BagRead? Bag(EntityId player)
    {
        if (!_items || Items.Read(player) is not { } inv) return null;
        var (bar0, bar1) = ActionBars(player);
        _bagSlotsBuf.Clear();
        if (_bagSlotsBuf.Capacity < inv.Slots.Count) _bagSlotsBuf.Capacity = inv.Slots.Count;
        try
        {
            foreach (var s in inv.Slots)
            {
                var at = s.Link >= 0 && s.Link < inv.Inventories.Count ? inv.Inventories[s.Link].Inventory.Value : 0u;
                _bagSlotsBuf.Add(new KilnAutoLoot.Core.InventorySlotRead(s.IsEmpty ? 0 : s.Item.Value, s.IsEmpty ? 0 : s.Count,
                    s.Category == InventoryCategory.Generic, at));
            }
            var (list, free) = KilnAutoLoot.Core.BackpackRead.From(_bagSlotsBuf, bar0, bar1);
            return new BagRead(list, free);
        }
        finally
        {
            _bagSlotsBuf.Clear();
        }
    }

    /// <summary>The player's two action-bar inventories (Ecs.SlotSelection.actionbarEntityIds); 0 = not known.</summary>
    private static (uint, uint) ActionBars(EntityId player)
    {
        try
        {
            return Ecs.TryGet<Ecs.SlotSelection>(player, out var sel)
                ? (sel.actionbarEntityIds[0].id, sel.actionbarEntityIds[1].id)
                : (0u, 0u);
        }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException) { return (0u, 0u); }
    }

    public int StackSizeWish => WorldData.AppliedStackSize;

    private long _lootRevision = long.MinValue;
    private double _lootFactor = 2;

    /// <summary>Kiln.Settings' resourceDropStackAmountFactor, read again when kiln.settings saw a change (its revision);
    /// 2 (the game's largest) while it cannot be read (no kiln.settings, not ready yet, an odd value).</summary>
    public double LootAmountFactor
    {
        get
        {
            try
            {
                if (!Kiln.Settings.Available || !Kiln.Settings.Ready) return 2;
                long revision = Kiln.Settings.Revision;
                if (revision != _lootRevision)
                {
                    _lootRevision = revision;
                    var v = Kiln.Settings.Get("resourceDropStackAmountFactor");
                    _lootFactor = v is IConvertible c && c.ToDouble(System.Globalization.CultureInfo.InvariantCulture) is var f &&
                                  double.IsFinite(f) && f > 0 ? f : 2;
                }
                return _lootFactor;
            }
            catch (Exception e) when (e is KilnUnavailableException or NotSupportedException or InvalidOperationException
                                          or KeyNotFoundException or ArgumentException or FormatException or InvalidCastException)
            {
                return 2;
            }
        }
    }

    public bool SightAvailable => _sight;

    internal static readonly VoxelSightOptions CorpseSightOptions = new() { ToOffset = new(0, SightTrace.BodyHeight, 0) };

    internal static readonly VoxelSightOptions CorpseUpperSightOptions = new() { ToOffset = new(0, SightTrace.UpperHeight, 0) };

    /// <summary>The three samples' options (primary, corpse body, corpse upper) that also see doors (0.2.22, Kiln
    /// 0.2.0-dev.32.12); null where this Kiln has no SeeDoors.</summary>
    private static readonly VoxelSightOptions?[] DoorSightOptions =
        [DoorSight.With(null), DoorSight.With(CorpseSightOptions), DoorSight.With(CorpseUpperSightOptions)];

    internal Client.SightRayOverlay? SightRays { get; init; }

    public SightAnswer LineOfSight(EntityId player, EntityId target, SightSample sample = SightSample.Primary, bool corpse = false)
    {
        var options = sample switch
        {
            SightSample.CorpseBody => CorpseSightOptions,
            SightSample.CorpseUpper => CorpseUpperSightOptions,
            _ => null,
        };
        // 0.2.22: a closed door hides what is behind it where Kiln sees doors (queries.doors, read for each check)
        var doors = _sight && DoorSightOptions[(int)sample] is not null && DoorSight.Available;
        if (doors) options = DoorSightOptions[(int)sample];
        var r = _sight ? Queries.VoxelLineOfSight(player, target, options) : null;
        var answer = ReadSight(r, doors);
        // Only the hosting player's corpse checks. Observe the existing answer; never cast another ray.
        if (corpse && SightRays is { Recording: true } overlay && Client.SightRayOverlay.CanDraw(answer) &&
            Kiln.Client.IsHosting && Kiln.Client.HasLocalPlayer && player == Kiln.Client.LocalPlayer &&
            World.TryGetPosition(player, out var from) && World.TryGetPosition(target, out var to))
            overlay.Record(target, sample, answer, from, to, options, Environment.TickCount64);
        // A lower sample's Unknown cannot override the primary's known voxel hit. Its reason goes only to the watched
        // entity's /near trace, not the global "height fallback decides" line (which applies to primary Unknown).
        if (answer.State == Sight.Unknown && sample == SightSample.Primary && !_sightUnknownLogged)
        {
            _sightUnknownLogged = true;
            logOnce(SightUnknownLine(r?.Reason, r is null ? Capabilities.Why("queries.line_of_sight") : ""));
        }
        return answer;
    }

    /// <summary>Kiln's answer as the loop reads it: <c>Ok</c> first, anything else is no answer (Later or Unknown). With
    /// <paramref name="doors"/> (SeeDoors asked) a hidden answer without a voxel is a closed door, and a door Kiln could
    /// not judge stays Unknown (never visible); both carry the door's name (0.2.22).</summary>
    internal static SightAnswer ReadSight(VoxelSightResult? r, bool doors = false) => r is { Ok: true }
        ? new(r.Visible ? Sight.Visible : Sight.Hidden,
            r.Obstruction is { } h ? new SightHit(h.Position, h.Distance, h.Material, h.Voxel) : null,
            Door: doors && !r.Visible && r.Obstruction is null ? DoorSight.NameOf(r) : null)
        : new(AskNextStep(r?.Reason) ? Sight.Later : Sight.Unknown, Reason: r?.Reason,
            Door: doors && r is not null && DoorSight.Undecided(r.Reason) ? DoorSight.NameOf(r) : null);

    /// <summary>The refusals Kiln answers with "ask again in the next step": the step's shared ray budget
    /// (BudgetExceeded) and, since 0.2.22, the mod's own strict frame budget (FrameBudget, Kiln dev.32). Before 0.2.22 a
    /// FrameBudget refusal counted as "not known", so the height window (0 = no limit) decided the target. Also, since
    /// 0.2.22, Kiln's list of doors being rebuilt (DoorIndexUnavailable, Kiln 0.2.0-dev.32.12: entities came or went
    /// since its last look; ask again after its next refresh, a few steps later): no answer, but no reason to leave the
    /// target for a whole retry either.</summary>
    internal static bool AskNextStep(string? reason) => reason is "BudgetExceeded" or "FrameBudget" or DoorSight.IndexUnavailable;

    /// <summary>kiln.log's line (once a world) for line of sight without an answer: <paramref name="reason"/> is the
    /// check's own (NotLoaded while a world loads, ...), null when the server has no check (<paramref name="why"/>
    /// says why). Without the check a target counts as visible, and the height window decides what is in reach (0.2.8);
    /// a check that did not answer leaves the target (0.2.22).</summary>
    internal static string SightUnknownLine(string? reason, string why) => reason is null
        ? $"line of sight is not available here ({why}): every target counts as visible, and the height window " +
          "(heightAbove, heightBelow; 0 = no limit) decides what is in reach"
        : $"line of sight did not answer ({reason}): with Only what I can see on, a target is left until a check " +
          "answers (counter log: sightUnknown=)";

    public void Interact(EntityId guest, EntityId host, uint offerId) => Gameplay.Inject.Interact(guest, host, offerId);

    public void Loot(EntityId guest, EntityId host) =>
        Gameplay.Inject.Loot(guest, host, 0, lootAll: true, bypassInteraction: true);

    public bool PickupMovesAvailable => PickupMoves.Available;

    public void Move(EntityId from, ulong slot, EntityId to, int count, bool asPickup, Action<MoveAnswer> done,
        Action<IReadOnlyList<MovedGear>>? moved = null)
    {
        var scheduler = AutoLootMod.Scheduler;
        if (!_moves || scheduler is null)
        {
            done(new(MoveOutcome.Failed, 0, "Unavailable", !_moves ? "items.move unavailable" : "no tick scheduler", 0));
            return;
        }
        Task<MoveResult> task;
        try { task = Items.Move(from, new SlotId(slot), to, Math.Max(0, count), PickupMoves.Options(asPickup, to)); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            done(new(MoveOutcome.Failed, 0, ex.GetType().Name, ex.Message, 0));
            return;
        }
        task.ContinueWith(t =>
        {
            var answer = t.IsCompletedSuccessfully ? Answer(t.Result, slot)
                : new MoveAnswer(MoveOutcome.Failed, 0, t.IsCanceled ? "Canceled" : "Faulted", t.Exception?.GetBaseException().Message ?? "task canceled", 0);
            var gear = t.IsCompletedSuccessfully ? GearOf(t.Result) : [];
            scheduler.Post(() =>
            {
                moved?.Invoke(gear);
                done(answer);
            });
        }, TaskScheduler.Default);
    }

    /// <summary>The gear a move brought, from its ledger: gear keeps its item entity and stamp through a committed move
    /// (never salvage a planned or rolled-back one); each with the slot it landed in.</summary>
    internal static IReadOnlyList<MovedGear> GearOf(MoveResult result)
    {
        if (!result.Succeeded || result.DryRun) return [];
        var gear = new List<MovedGear>();
        foreach (var c in result.Changes)
            if (c.Amount > 0 && !c.ItemEntity.IsNone && !gear.Any(g => g.Entity == c.ItemEntity))
                gear.Add(new MovedGear(c.ItemEntity, c.Item.Value, c.To.Value, c.Ref.Entity.Serial));
        return gear;
    }

    internal static MoveAnswer Answer(MoveResult result, ulong slot)
    {
        var outcome = result.Status switch
        {
            ItemsStatus.Done => MoveOutcome.Done,
            ItemsStatus.NoRoom or ItemsStatus.Partial => MoveOutcome.NoRoom,
            _ => MoveOutcome.Failed,
        };
        var confirmed = result.Succeeded && !result.DryRun
            ? result.Changes.Where(c => c.From.Value == slot && c.Amount > 0).Sum(c => c.Amount) : 0;
        return new(outcome, confirmed, result.Status.ToString(),
            $"{result.Message} (game error {result.GameError}, canceled {result.Canceled}, steps {result.Steps}, dry run {result.DryRun})", result.Done);
    }

    private static bool Flag(bool b) => b;
    private static bool Flag(byte b) => b != 0;
}
