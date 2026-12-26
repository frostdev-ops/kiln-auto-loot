// SPDX-License-Identifier: MIT
// Guards entities that yield items from DefaultInventory without an Inventory component (wild plants, ripe crops,
// fog-nest crystals, creature drop piles, bait swarms, dual-component pickups) against double yields when Auto Loot's
// injected LootInteractionEvent meets a player's E press or another player's Auto Loot in the same server step or
// before destroy_loot_container removes the entity.
//
// In the game's immediate_loot_action (Path B: Inventory == null && DefaultInventory != null), InventoryAddItems creates
// items anew and commits even when DestroyOnLoot.shouldDestroy is already 1; DestroyOnLoot.shouldDestroy == 1 (or the
// DestroyOnLootActivated tag) is set iff a prior attempt committed (a full bag rolls back and leaves shouldDestroy 0).
// Tick thread only; zero heap allocations on the hot LootEvent path.
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

internal sealed class PlantLootGuard(IGame game, IClock clock)
{
    public const int MaxTracked = 2048;
    public const int MaxRecent = 128;
    public const long ForgetMs = 120_000;
    public const long SentMs = 2_000;
    public const long InFlightMs = 200;

    private struct Entry
    {
        public long ArmedAtMs;
        public long ArmedTickSeq;
        public long SpawnStamp;
        public ulong LastStep;
        public EntityId LastBy;
        public long LastAtMs;
    }

    private struct Recent
    {
        public ulong Step;
        public EntityId Guest;
        public long AtMs;
        public long TickSeq;
        public long SpawnStamp;
    }

    private readonly Dictionary<EntityId, Entry> _armed = new();
    private readonly Dictionary<EntityId, Recent> _recentPlayer = new();
    private long _tickSeq;

    /// <summary>Total duplicate LootEvents canceled by this guard in the current world.</summary>
    public long Refused { get; private set; }

    /// <summary>Advances the guard's internal server-tick sequence once per tick (end of LootServer.OnTick).</summary>
    public void AdvanceTick() => _tickSeq++;

    /// <summary>Drops all per-world state at world stop/reset.</summary>
    public void Clear()
    {
        _armed.Clear();
        _recentPlayer.Clear();
        _tickSeq = 0;
        Refused = 0;
    }

    /// <summary>True when a take for <paramref name="host"/> is already in flight on this tick (a player's E press seen
    /// in this tick's Pre, or another player's Auto Loot injected within the last tick and <see cref="InFlightMs"/>),
    /// so Auto Loot should wait a scan instead of queueing a competing loot-all.</summary>
    public bool ShouldWait(EntityId host, long stamp)
    {
        var now = clock.NowMs;
        if (_recentPlayer.TryGetValue(host, out var recent))
        {
            if (recent.SpawnStamp == stamp && recent.TickSeq == _tickSeq) return true;
            if (recent.SpawnStamp != stamp || now - recent.AtMs >= SentMs) _recentPlayer.Remove(host);
        }
        if (_armed.TryGetValue(host, out var entry))
        {
            if (entry.SpawnStamp != stamp)
            {
                _armed.Remove(host);
                return false;
            }
            if (_tickSeq - entry.ArmedTickSeq <= 1 && now - entry.ArmedAtMs < InFlightMs) return true;
        }
        return false;
    }

    /// <summary>Arms <paramref name="host"/> right before Auto Loot sends a DefaultInventory loot-all for it.</summary>
    public void Arm(EntityId host, long stamp)
    {
        var now = clock.NowMs;
        if (_armed.TryGetValue(host, out var existing) && existing.SpawnStamp == stamp)
        {
            existing.ArmedAtMs = now;
            existing.ArmedTickSeq = _tickSeq;
            _armed[host] = existing;
            return;
        }
        if (_armed.Count >= MaxTracked) PruneArmed(now);
        var entry = new Entry
        {
            ArmedAtMs = now,
            ArmedTickSeq = _tickSeq,
            SpawnStamp = stamp,
        };
        if (_recentPlayer.TryGetValue(host, out var recent))
        {
            if (recent.SpawnStamp == stamp && now - recent.AtMs < SentMs)
            {
                entry.LastStep = recent.Step;
                entry.LastBy = recent.Guest;
                entry.LastAtMs = recent.AtMs;
            }
            _recentPlayer.Remove(host);
        }
        _armed[host] = entry;
    }

    /// <summary>Evaluates a surviving <see cref="LootEvent"/> at <see cref="EventPriority.Lowest"/>.
    /// Returns true when the event must be canceled to prevent a double yield; <paramref name="unlootInjected"/> is
    /// true when an injected Auto Loot event was canceled for a same-step race (not because the target is already
    /// taken), so Auto Loot can retry on the next scan if the competing take rolls back (full bags).</summary>
    public bool Refuse(LootEvent e, out bool unlootInjected)
    {
        unlootInjected = false;
        if (e.Canceled || e.Host.IsNone) return false;
        var now = clock.NowMs;
        var stamp = game.SpawnStamp(e.Host);

        if (_armed.TryGetValue(e.Host, out var entry))
        {
            if (entry.SpawnStamp != stamp)
            {
                _armed.Remove(e.Host);
            }
            else
            {
                var taken = game.LootTaken(e.Host);
                if (taken == TakenState.Taken)
                {
                    Refused++;
                    return true;
                }
                if (IsStaleOffer(e)) return false;

                // At most one non-stale take may enter immediate_loot_action in the same simulation step.
                if (!entry.LastBy.IsNone && entry.LastStep == e.Step)
                {
                    Refused++;
                    unlootInjected = e.Injected;
                    return true;
                }
                // Fallback when DestroyOnLoot cannot be read: hold competing takes briefly after one went through.
                if (taken == TakenState.Unknown && !entry.LastBy.IsNone && now - entry.LastAtMs < SentMs)
                {
                    Refused++;
                    unlootInjected = e.Injected;
                    return true;
                }
                entry.LastStep = e.Step;
                entry.LastBy = e.Guest;
                entry.LastAtMs = now;
                _armed[e.Host] = entry;
                return false;
            }
        }

        // Unarmed host: never cancel (Auto Loot did not touch this entity). Record a real player's non-stale take on a
        // DefaultInventory-without-Inventory target so a scan later in this same tick waits instead of racing it.
        if (!e.Injected && e.ByPlayer && !game.HasInventory(e.Host) && game.HasDefaultInventory(e.Host) && !IsStaleOffer(e))
        {
            if (_recentPlayer.Count >= MaxRecent && !_recentPlayer.ContainsKey(e.Host)) PruneRecent(now);
            _recentPlayer[e.Host] = new Recent
            {
                Step = e.Step,
                Guest = e.Guest,
                AtMs = now,
                TickSeq = _tickSeq,
                SpawnStamp = stamp,
            };
        }
        return false;
    }

    private bool IsStaleOffer(LootEvent e)
    {
        if (e.BypassInteraction) return false;
        if (!game.TryOfferAccept(e.Host, out var accGuest, out var accOffer)) return false;
        return accGuest != e.Guest || accOffer != e.OfferId;
    }

    private void PruneArmed(long now)
    {
        foreach (var (k, v) in _armed)
            if (now - v.ArmedAtMs >= ForgetMs) _armed.Remove(k);
        if (_armed.Count < MaxTracked) return;
        // Still full: drop the oldest entry.
        EntityId oldest = default;
        var oldestAt = long.MaxValue;
        foreach (var (k, v) in _armed)
        {
            if (v.ArmedAtMs < oldestAt)
            {
                oldestAt = v.ArmedAtMs;
                oldest = k;
            }
        }
        if (!oldest.IsNone) _armed.Remove(oldest);
    }

    private void PruneRecent(long now)
    {
        foreach (var (k, v) in _recentPlayer)
            if (now - v.AtMs >= SentMs) _recentPlayer.Remove(k);
        if (_recentPlayer.Count < MaxRecent) return;
        EntityId oldest = default;
        var oldestAt = long.MaxValue;
        foreach (var (k, v) in _recentPlayer)
        {
            if (v.AtMs < oldestAt)
            {
                oldestAt = v.AtMs;
                oldest = k;
            }
        }
        if (!oldest.IsNone) _recentPlayer.Remove(oldest);
    }
}
