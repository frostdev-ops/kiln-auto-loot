// SPDX-License-Identifier: MIT
// The game layer of the loot loop: every Kiln call the loop makes goes through IGame, so
// tests/Offline/Server drives the whole loop with a fake world. KilnGame is the real one (tick thread only).
// The types here use only Kiln.Api's EntityId and WorldPosition, never a service assembly's type, so the offline tests
// load without Kiln's service DLLs.
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

/// <summary>A player in the world this step: in game, alive, with a position.</summary>
/// <param name="UiOpen">The game's own replicated UI state (PlayerStateId.InFullScreenUi or ClientUiIsInLootingMenu):
/// the window signal for players whose game has no Kiln Auto Loot.</param>
/// <param name="NearBase">In a base or near a build zone (PlayerStateId.InBase or IsNearBuildingZone): decor
/// stays.</param>
/// <param name="MayOpenInventories">The player's user group may access inventories (enshrouded_server.json
/// canAccessInventories), or the server does not know the group's rights (Player.PermissionsKnown false): farm animals,
/// which live in a base, are taken from only then.</param>
internal readonly record struct GamePlayer(EntityId Entity, WorldPosition Position, bool UiOpen, bool NearBase = false,
    bool MayOpenInventories = true);

/// <summary>Spawn.Inspect's answer: the template behind the entity and the spawn serial (ids are reused).</summary>
internal readonly record struct Inspected(Guid? Template, ulong Serial);

/// <summary>InteractionOfferRuntime: present, disabled, the current offer id.</summary>
internal readonly record struct Offer(bool Present, bool Disabled, uint OfferId)
{
    public bool Usable => Present && !Disabled;
    public static readonly Offer None = new(false, false, 0);
}

/// <summary>One non-empty inventory slot of a container. <see cref="Id"/> is Kiln's SlotId value. <see cref="Rarity"/>:
/// the slot's ItemRarity (0 common .. 4 legendary), -1 when the read gives none.</summary>
internal readonly record struct ContainerSlot(ulong Id, uint Item, int Count, int Rarity = -1);

/// <summary>A ground pickup's amount and rarity (the pickup component's pickupAmount, rarity; rarity -1 = not known).</summary>
internal readonly record struct GroundItem(int Amount, int Rarity);

/// <summary>A player's inventories as one read: every non-empty slot, and the free backpack slots (-1 = not known).</summary>
internal sealed record BagRead(IReadOnlyList<BagSlot> Slots, int FreeSlots);

/// <summary>Whether the game has already committed a destroy-on-loot take on an entity (DestroyOnLootActivated tag or
/// DestroyOnLoot.shouldDestroy). <see cref="NotTaken"/> means DestroyOnLoot is present, active and still unflagged:
/// if a previous attempt did not flip it, that attempt rolled back or was ignored.</summary>
internal enum TakenState { Unknown, NotTaken, Taken }

/// <summary>The line-of-sight answer.</summary>
internal enum Sight
{
    Visible,
    Hidden,
    /// <summary>The service cannot answer (not loaded yet while a world loads, or off): treat as visible, and let the
    /// height window decide meanwhile (LootLoop.SightDecides).</summary>
    Unknown,
    /// <summary>The shared ray budget of this step is spent: ask again next scan.</summary>
    Later,
}

internal enum MoveOutcome { Done, NoRoom, Failed }

/// <summary>The service's actual answer, not the planned take. Confirmed is the committed source-slot ledger amount;
/// -1 is an older fake's answer without a ledger (never used by KilnGame). Raw status/reason survive for diagnostics.</summary>
internal readonly record struct MoveAnswer(MoveOutcome Outcome, int Confirmed = -1, string Status = "", string Detail = "", int Reported = -1)
{
    public static implicit operator MoveAnswer(MoveOutcome outcome) => new(outcome);
}

/// <summary>One piece of gear a slot move brought (its ledger): the item entity, the item, the player's slot it landed
/// in (Kiln's SlotId value: the 8-slot inventory entity, the index in the high 32 bits) and its stamp (MoveChange.Ref).
/// Gear keeps its item entity and stamp through a move; the salvage rules take it only by both.</summary>
internal readonly record struct MovedGear(EntityId Entity, uint Item, ulong Slot, ulong Stamp = 0)
{
    public ItemKey Key => new(Entity, Stamp);
}

/// <summary>One of the loop's slot moves into a player that brought gear, for the salvage rules: each piece exactly as
/// the move's result names it. <see cref="WorldLoot"/>: the source is world loot (TemplateTable.IsWorldLoot of the
/// template the loop approved when it sent the move; the source may be gone by the answer). <see cref="Before"/>: how
/// far the salvage rules' history of carried items went when the loop sent the move (SalvageIntake.Mark); a piece seen
/// carried up to there was in someone's hands before the move. Null when unknown: then any sighting counts.</summary>
internal sealed record GearMove(EntityId Player, EntityId Source, bool WorldLoot, IReadOnlyList<MovedGear> Gear, ulong? Before = null);

internal interface IGame
{
    /// <summary>Players in game, alive, with a position (Players.All).</summary>
    IReadOnlyList<GamePlayer> Players();

    /// <summary>World.Find: every entity with the component. One map pass; the loop calls it once per scan.</summary>
    IReadOnlyList<EntityId> Find(string component);

    /// <summary>Nearby.Within: the candidates within <paramref name="radius"/> of a point, nearest first.</summary>
    IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius);

    /// <summary>World.Position.</summary>
    WorldPosition? PositionOf(EntityId entity);

    /// <summary>True when <paramref name="at"/> lies inside an active player Flame Altar build zone (abandoned altars
    /// left out).</summary>
    bool InAltarBase(WorldPosition at) => false;

    /// <summary>Spawn.Inspect.</summary>
    Inspected? Inspect(EntityId entity);

    /// <summary>The entity's SpawnTime component (ECS time in nanoseconds), 0 when it has none (what the save loaded).
    /// With the id it names one entity: the game hands a freed id to the next new one, and Inspected.Serial is 0 for
    /// whatever the game spawned itself (corpses, drops).</summary>
    long SpawnStamp(EntityId entity);

    /// <summary>Spawn.Template(guid).Name: a template's name (diagnostics only), null when unknown.</summary>
    string? TemplateName(Guid template);

    /// <summary>The component a live ground pickup has on this game build (Core/PickupLayout): DynamicRuntimePickupItem
    /// since Enshrouded's update of 2026-12-01, PickupItem before it. The loop's candidate list.</summary>
    string PickupComponent { get; }

    /// <summary>True on a build whose game gives a pickup with item id 0 its template's item (DynamicRuntimePickupItem,
    /// since Enshrouded's update of 2026-12-01). False before it: there item id 0 is a pickup the game has not given its
    /// item yet (a drop just spawned), judged as before (0.2.17), never as its template's item.</summary>
    bool PickupItemFromTemplate { get; }

    /// <summary>The item id of a ground pickup: true when the entity has the build's pickup component. 0 = it carries
    /// none of its own: since 2026-12-01 a pickup the world placed, which the game gives its template's item
    /// (<see cref="PickupItemFromTemplate"/>); before it, one with no item yet.</summary>
    bool TryPickupItem(EntityId entity, out uint itemId);

    /// <summary>A ground pickup's amount and rarity; null when the entity has no pickup, or (since 2026-12-01) its
    /// template holds them.</summary>
    GroundItem? PickupDetails(EntityId entity);

    /// <summary>The entity has an Inventory (mushrooms, stone piles: pickups taken with a loot-all).</summary>
    bool HasInventory(EntityId entity);

    /// <summary>True when the entity has a DefaultInventory component whose drop-table GUID is non-zero (the
    /// immediate_loot_action path that creates items anew when the entity has no Inventory).</summary>
    bool HasDefaultInventory(EntityId entity) => false;

    /// <summary>Whether the game has already committed a destroy-on-loot harvest/take on this entity.</summary>
    TakenState LootTaken(EntityId entity) => TakenState.Unknown;

    /// <summary>Ecs.InteractionOfferRuntime.</summary>
    Offer OfferOf(EntityId entity);

    /// <summary>Reads InteractionOfferRuntime.lastAcceptData (guest and offerId) for stale-offer checks on non-bypass
    /// LootEvents. False when the component or its reflection layout is unavailable.</summary>
    bool TryOfferAccept(EntityId entity, out EntityId guest, out uint offerId)
    {
        guest = default;
        offerId = 0;
        return false;
    }

    /// <summary>A dead creature: Combat.GetHealth Dead, or the loot marker the game puts on a dead enemy
    /// (DisableColliderModeChanges, transform_to_loot).</summary>
    bool IsDead(EntityId entity);

    /// <summary>Items.Read: the non-empty slots, or null when the entity has no readable inventory.</summary>
    IReadOnlyList<ContainerSlot>? Slots(EntityId container);

    /// <summary>The free backpack slots of the player (Bag: the Generic inventories but the action bars); -1 when unknown.</summary>
    int FreeSlots(EntityId player);

    /// <summary>Items.Read of the player: every non-empty slot of the player's inventories (Generic = backpack) and the
    /// free backpack slots; null when it cannot be read.</summary>
    BagRead? Bag(EntityId player);

    /// <summary>The stack size the server's maxStack setting has applied in this world (0 = the game's own sizes,
    /// also when kiln.content could not apply it).</summary>
    int StackSizeWish { get; }

    /// <summary>The world's Loot Amount (game setting resourceDropStackAmountFactor, 0.25-2): the game scales every
    /// default inventory's counts by it when it hands one over. 2, the largest, when it cannot be read.</summary>
    double LootAmountFactor { get; }

    /// <summary>The server can check line of sight (capability queries.line_of_sight, and no call said otherwise).</summary>
    bool SightAvailable { get; }

    /// <summary>One Queries.VoxelLineOfSight ray: the ordinary standing-height target, or one of two explicit body-column
    /// samples (same player start). Only the loot loop, after real voxel hits on a released corpse, asks for the latter.</summary>
    SightAnswer LineOfSight(EntityId player, EntityId target, SightSample sample = SightSample.Primary, bool corpse = false);

    /// <summary>Gameplay.Inject.Interact: the AcceptOfferedInteractionEvent pressing E sends ("accept").</summary>
    void Interact(EntityId guest, EntityId host, uint offerId);

    /// <summary>Gameplay.Inject.Loot with lootAll and bypassInteraction ("loot-all").</summary>
    void Loot(EntityId guest, EntityId host);

    /// <summary>Kiln's moves like a pickup work here (MoveOptions.AsPickup, Kiln 0.2.0-dev.32.11 or newer; PickupMoves):
    /// a slot move into a player then commits with the game's pickup notice, as the game's own loot-all does.</summary>
    bool PickupMovesAvailable { get; }

    /// <summary>Items.Move of a slot into the player's inventory, <paramref name="count"/> of it (0 = the whole slot);
    /// <paramref name="asPickup"/>: like a pickup (only where <see cref="PickupMovesAvailable"/>, only into a player);
    /// <paramref name="done"/> runs on the tick thread when the game answered; <paramref name="moved"/> (optional) gets
    /// the gear the move brought, before done.</summary>
    void Move(EntityId from, ulong slot, EntityId to, int count, bool asPickup, Action<MoveAnswer> done,
        Action<IReadOnlyList<MovedGear>>? moved = null);
}
