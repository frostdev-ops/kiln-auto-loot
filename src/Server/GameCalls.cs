// SPDX-License-Identifier: MIT
// The loop's game, with each call of the scan's target phase timed by kind (0.2.22). HadToRegister's 0.2.20 game
// (2026-12-02) held one server step 2772 ms in "the target rules and game reads", 24 targets looked at, and nothing
// said which game call it was. While On (LootLoop sets it for the targets only) every call is timed: the step's
// slowest call and the step's time per kind go into the "slow scan" line in kiln.log, the window's into the counter
// log's timing line. Off, a call goes straight through. Tick thread.
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

internal enum GameCall
{
    Players, Find, Within, PositionOf, InAltarBase, Inspect, SpawnStamp, TemplateName, TryPickupItem, PickupDetails, HasInventory,
    HasDefaultInventory, LootTaken, OfferOf, TryOfferAccept, IsDead, Slots, FreeSlots, Bag, LineOfSight, Interact, Loot, Move,
}

internal sealed class GameCalls(IGame game, Func<long> micros) : IGame
{
    private const int Kinds = (int)GameCall.Move + 1;
    private static readonly string[] Names = Enum.GetNames<GameCall>();

    /// <summary>Calls are timed while true.</summary>
    public bool On;

    private readonly long[] _stepMicros = new long[Kinds], _windowMicros = new long[Kinds];
    private readonly int[] _stepCount = new int[Kinds], _windowCount = new int[Kinds];
    private (GameCall Call, long Micros, EntityId Entity) _slowest, _windowSlowest;

    /// <summary>The step's numbers start from nothing (LootLoop.Continue); timing is off until the targets.</summary>
    public void BeginStep()
    {
        On = false;
        Array.Clear(_stepMicros);
        Array.Clear(_stepCount);
        _slowest = default;
    }

    /// <summary>The step's slowest call, for its key line (in what were the "slow scan" line's last numbers); the
    /// slowest call and the most time per kind, for the step that crossed the slow-step mark. Empty without a call.</summary>
    public string StepText()
    {
        if (_slowest.Micros == 0 && Array.TrueForAll(_stepCount, c => c == 0)) return "";
        var text = $", slowest game call {Names[(int)_slowest.Call]} {LootLoop.Ms(_slowest.Micros)} ms" +
                   (_slowest.Entity.IsNone ? "" : $" (entity {_slowest.Entity.Value})");
        return text + "; by call: " + Top(_stepMicros, _stepCount, ms: true);
    }

    /// <summary>The counter log's part of the timing line (5 s): the time per kind of call of the targets, the slowest
    /// call; then the window starts again.</summary>
    public string WindowText()
    {
        if (Array.TrueForAll(_windowCount, c => c == 0)) return "";
        var text = $" | target calls: {Top(_windowMicros, _windowCount, ms: false)}; slowest " +
                   $"{Names[(int)_windowSlowest.Call]} {_windowSlowest.Micros} us" +
                   (_windowSlowest.Entity.IsNone ? "" : $" (entity {_windowSlowest.Entity.Value})");
        Array.Clear(_windowMicros);
        Array.Clear(_windowCount);
        _windowSlowest = default;
        return text;
    }

    /// <summary>The kinds with calls, most time first, at most 5.</summary>
    private static string Top(long[] spent, int[] count, bool ms)
    {
        Span<int> order = stackalloc int[Kinds];
        var n = 0;
        for (var i = 0; i < Kinds; i++)
            if (count[i] > 0) order[n++] = i;
        var kinds = order[..n].ToArray();
        Array.Sort(kinds, (a, b) => spent[b].CompareTo(spent[a]));
        return string.Join(", ", kinds.Take(5).Select(i =>
            $"{Names[i]} {(ms ? LootLoop.Ms(spent[i]) + " ms" : spent[i] + " us")} x{count[i]}"));
    }

    private long Start() => On ? micros() : -1;

    private void Done(GameCall call, long t0, EntityId entity = default)
    {
        if (t0 < 0) return;
        var spent = micros() - t0;
        var i = (int)call;
        _stepMicros[i] += spent;
        _stepCount[i]++;
        _windowMicros[i] += spent;
        _windowCount[i]++;
        if (spent >= _slowest.Micros) _slowest = (call, spent, entity);
        if (spent >= _windowSlowest.Micros) _windowSlowest = (call, spent, entity);
    }

    public IReadOnlyList<GamePlayer> Players()
    {
        var t0 = Start();
        var r = game.Players();
        Done(GameCall.Players, t0);
        return r;
    }

    public IReadOnlyList<EntityId> Find(string component)
    {
        var t0 = Start();
        var r = game.Find(component);
        Done(GameCall.Find, t0);
        return r;
    }

    public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius)
    {
        var t0 = Start();
        var r = game.Within(candidates, at, radius);
        Done(GameCall.Within, t0);
        return r;
    }

    public WorldPosition? PositionOf(EntityId entity)
    {
        var t0 = Start();
        var r = game.PositionOf(entity);
        Done(GameCall.PositionOf, t0, entity);
        return r;
    }

    public bool InAltarBase(WorldPosition at)
    {
        var t0 = Start();
        var r = game.InAltarBase(at);
        Done(GameCall.InAltarBase, t0);
        return r;
    }

    public Inspected? Inspect(EntityId entity)
    {
        var t0 = Start();
        var r = game.Inspect(entity);
        Done(GameCall.Inspect, t0, entity);
        return r;
    }

    public long SpawnStamp(EntityId entity)
    {
        var t0 = Start();
        var r = game.SpawnStamp(entity);
        Done(GameCall.SpawnStamp, t0, entity);
        return r;
    }

    public string? TemplateName(Guid template)
    {
        var t0 = Start();
        var r = game.TemplateName(template);
        Done(GameCall.TemplateName, t0);
        return r;
    }

    public string PickupComponent => game.PickupComponent;

    public bool PickupItemFromTemplate => game.PickupItemFromTemplate;

    public bool TryPickupItem(EntityId entity, out uint itemId)
    {
        var t0 = Start();
        var r = game.TryPickupItem(entity, out itemId);
        Done(GameCall.TryPickupItem, t0, entity);
        return r;
    }

    public GroundItem? PickupDetails(EntityId entity)
    {
        var t0 = Start();
        var r = game.PickupDetails(entity);
        Done(GameCall.PickupDetails, t0, entity);
        return r;
    }

    public bool HasInventory(EntityId entity)
    {
        var t0 = Start();
        var r = game.HasInventory(entity);
        Done(GameCall.HasInventory, t0, entity);
        return r;
    }

    public bool HasDefaultInventory(EntityId entity)
    {
        var t0 = Start();
        var r = game.HasDefaultInventory(entity);
        Done(GameCall.HasDefaultInventory, t0, entity);
        return r;
    }

    public TakenState LootTaken(EntityId entity)
    {
        var t0 = Start();
        var r = game.LootTaken(entity);
        Done(GameCall.LootTaken, t0, entity);
        return r;
    }

    public Offer OfferOf(EntityId entity)
    {
        var t0 = Start();
        var r = game.OfferOf(entity);
        Done(GameCall.OfferOf, t0, entity);
        return r;
    }

    public bool TryOfferAccept(EntityId entity, out EntityId guest, out uint offerId)
    {
        var t0 = Start();
        var r = game.TryOfferAccept(entity, out guest, out offerId);
        Done(GameCall.TryOfferAccept, t0, entity);
        return r;
    }

    public bool IsDead(EntityId entity)
    {
        var t0 = Start();
        var r = game.IsDead(entity);
        Done(GameCall.IsDead, t0, entity);
        return r;
    }

    public IReadOnlyList<ContainerSlot>? Slots(EntityId container)
    {
        var t0 = Start();
        var r = game.Slots(container);
        Done(GameCall.Slots, t0, container);
        return r;
    }

    public int FreeSlots(EntityId player)
    {
        var t0 = Start();
        var r = game.FreeSlots(player);
        Done(GameCall.FreeSlots, t0, player);
        return r;
    }

    public BagRead? Bag(EntityId player)
    {
        var t0 = Start();
        var r = game.Bag(player);
        Done(GameCall.Bag, t0, player);
        return r;
    }

    public int StackSizeWish => game.StackSizeWish;

    public double LootAmountFactor => game.LootAmountFactor;

    public bool SightAvailable => game.SightAvailable;

    public SightAnswer LineOfSight(EntityId player, EntityId target, SightSample sample = SightSample.Primary, bool corpse = false)
    {
        var t0 = Start();
        var r = game.LineOfSight(player, target, sample, corpse);
        Done(GameCall.LineOfSight, t0, target);
        return r;
    }

    public void Interact(EntityId guest, EntityId host, uint offerId)
    {
        var t0 = Start();
        game.Interact(guest, host, offerId);
        Done(GameCall.Interact, t0, host);
    }

    public void Loot(EntityId guest, EntityId host)
    {
        var t0 = Start();
        game.Loot(guest, host);
        Done(GameCall.Loot, t0, host);
    }

    public bool PickupMovesAvailable => game.PickupMovesAvailable;

    public void Move(EntityId from, ulong slot, EntityId to, int count, bool asPickup, Action<MoveAnswer> done,
        Action<IReadOnlyList<MovedGear>>? moved = null)
    {
        var t0 = Start();
        game.Move(from, slot, to, count, asPickup, done, moved);
        Done(GameCall.Move, t0, from);
    }
}
