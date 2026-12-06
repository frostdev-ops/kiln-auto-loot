// SPDX-License-Identifier: MIT
// 0.2.30: what "Trees with skipped items: Cut down" holds stays where it fell. PullHold points the game's area-loot tag
// of a held pickup at the pickup itself (area_loot's own release then takes it off) and has the mod's system program add
// AreaLootOverride {exclude}, so the game's auto-collect leaves it alone; the override is cleared again when the player
// it was set for no longer holds it, walks off or leaves, and when the mod unloads. FakePullWorld plays the game's part:
// the tags, the overrides, the stamps, the positions, and area_loot's release of a tag that names no player.
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Core;
using KilnAutoLoot.Offline.LootServerTests;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.Server;

internal sealed class FakePullWorld : PullHold.IWorld
{
    public sealed class Ent
    {
        public long Stamp = 1;
        public bool NeverSaved = true;
        public uint? Tag;          // AreaLoot.playerEntityId, null: no AreaLoot
        public byte? Override;     // AreaLootOverride.exclude, null: no AreaLootOverride
        public WorldPosition At;
    }

    public readonly Dictionary<EntityId, Ent> Entities = new();
    public int Finds, Releases;
    public bool ThrowFind, RefuseRelease;
    public EntityId ThrowPuller;

    public Ent Player(uint id, double x = 0) => Entities[new EntityId(id)] = new Ent { At = new WorldPosition(x, 0, 0) };

    public Ent Drop(uint id, uint? taggedFor = null, double x = 0.3) =>
        Entities[new EntityId(id)] = new Ent { Tag = taggedFor, At = new WorldPosition(x, 0, 0) };

    public Ent this[uint id] => Entities[new EntityId(id)];

    private readonly List<EntityId> _pulled = [];

    public ReadOnlySpan<EntityId> Pulled()
    {
        Finds++;
        if (ThrowFind) throw new InvalidOperationException("world.find is gone");
        _pulled.Clear();
        foreach (var (id, e) in Entities)
            if (e.Tag is not null) _pulled.Add(id);
        return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_pulled);
    }

    public bool TryPuller(EntityId drop, out EntityId player)
    {
        if (drop == ThrowPuller) throw new InvalidOperationException("the drop's pull tag cannot be read");
        player = Entities.TryGetValue(drop, out var e) && e.Tag is { } t ? new EntityId(t) : EntityId.None;
        return !player.IsNone;
    }

    public long Stamp(EntityId entity) => Entities.TryGetValue(entity, out var e) ? e.Stamp : 0;
    public bool NeverSaved(EntityId drop) => Entities.TryGetValue(drop, out var e) && e.NeverSaved;
    public bool HasOverride(EntityId drop) => Entities.TryGetValue(drop, out var e) && e.Override is not null;

    public bool Release(EntityId drop)
    {
        if (RefuseRelease || !Entities.TryGetValue(drop, out var e) || e.Tag is null) return false;
        e.Tag = drop.Value;
        Releases++;
        return true;
    }

    public bool SetExclude(EntityId drop, bool exclude)
    {
        if (!Entities.TryGetValue(drop, out var e) || e.Override is null) return false;
        e.Override = exclude ? (byte)1 : (byte)0;
        return true;
    }

    public bool TryPosition(EntityId entity, out WorldPosition at)
    {
        at = Entities.TryGetValue(entity, out var e) ? e.At : default;
        return Entities.ContainsKey(entity);
    }

    /// <summary>The game's step: area_loot releases a tag that names an entity without the player components (here: one
    /// that is not a player, i.e. the drop itself), then the step's command buffer lands the program's adds (an add to an
    /// entity that has the component keeps the old value).</summary>
    public List<EntityId> GameStep(PullHold pulls, int room = int.MaxValue)
    {
        foreach (var (id, e) in Entities)
            if (e.Tag == id.Value) e.Tag = null;
        var added = new List<EntityId>();
        while (pulls.NextAdd(out var drop, out var stamp))
        {
            // The real worker reads its declared SpawnTime accessor immediately before QueueAdd.
            if (Stamp(drop) != stamp) continue;
            if (added.Count == room)
            {
                pulls.Full();
                break;
            }
            if (Entities.TryGetValue(drop, out var e)) e.Override ??= 1;
            added.Add(drop);
            pulls.Done();
        }
        return added;
    }
}

public sealed class PullHoldTests
{
    private const uint Logs = 722268629, Twigs = 1798662696, Resin = 4109728689;
    private const uint P = 16, Other = 17, Drop = 100;

    private readonly FakePullWorld _world = new();
    private readonly PickupHold _hold = new(_ => { });
    private readonly PullHold _pulls = new();
    private readonly Dictionary<EntityId, uint?> _items = new();
    private long _now = 1_000;

    public PullHoldTests()
    {
        _world.Player(P);
        _world.Player(Other);
    }

    private static ItemFilter Skip(params uint[] items) => ItemFilter.SkipOnly(new IgnoreList("", ItemTable.Empty()).WithIds(items));

    private static PlayerLoot Player(uint id, ItemFilter filter) => new(new EntityId(id), new FakeClock()) { Filter = filter };

    private PlayerLoot Holding(uint id, params uint[] skip)
    {
        var p = Player(id, Skip(skip));
        _hold.Set(p, on: true);
        return p;
    }

    private FakePullWorld.Ent Tagged(uint id, uint item, uint taggedFor = P, double x = 0.3)
    {
        _items[new EntityId(id)] = item;
        return _world.Drop(id, taggedFor, x);
    }

    private void Step(long ms = 0)
    {
        _now += ms;
        _pulls.Step(_world, _hold, d => _items.TryGetValue(d, out var i) ? i : null, _now);
    }

    [Fact]
    public void A_held_drop_tagged_for_its_player_is_released_and_excluded_once()
    {
        Holding(P, Twigs);
        var drop = Tagged(Drop, Twigs);

        Step();

        Assert.Equal(Drop, drop.Tag);                 // area_loot's own release takes it off in the coming step
        Assert.Equal(1, _pulls.Stopped);
        Assert.Equal(1, _pulls.Count);
        Assert.True(_pulls.Keeps(new EntityId(Drop)));
        Assert.Equal([new EntityId(Drop)], _world.GameStep(_pulls));
        Assert.Null(drop.Tag);
        Assert.Equal((byte)1, drop.Override);         // the action sequence leaves it alone from now on
        Assert.Equal(1, _pulls.Added);

        Step();
        Assert.Empty(_world.GameStep(_pulls));        // nothing added twice
        Assert.Equal(1, _pulls.Stopped);
        Assert.Equal(1, _world.Releases);
    }

    [Fact]
    public void Drops_it_must_not_touch_are_left_to_the_game()
    {
        Holding(P, Twigs);
        _world.Player(18);
        var cases = new[]
        {
            Tagged(101, Twigs, taggedFor: Other),   // another player, without the choice: as before
            Tagged(102, Logs),                       // an item the filter takes: the game collects it
            Tagged(103, 0),                          // an item not known
            Tagged(104, Twigs),                      // a drop the game saves
            Tagged(105, Twigs),                      // one with an override of its own (corpse loot)
            Tagged(106, Twigs),                      // no SpawnTime
            Tagged(107, Twigs, taggedFor: 107),      // released already (the tag names itself)
        };
        cases[3].NeverSaved = false;
        cases[4].Override = 0;
        cases[5].Stamp = 0;
        _world.Drop(108, P);                        // no item read for it at all

        Step();

        Assert.Equal(new[] { Other, P, P, P, P, P, 107u }, cases.Select(c => c.Tag!.Value));
        Assert.Equal((byte)0, cases[4].Override);   // its own, untouched
        Assert.Equal(P, _world[108].Tag);
        Assert.Equal(0, _pulls.Stopped);
        Assert.Equal(0, _pulls.Count);
        Assert.Equal(0, _world.Releases);
        Assert.Empty(_world.GameStep(_pulls));
        // 0.2.31: each gate counts what it left (untagged, no stamp, others, taken, saved, own, no release)
        Assert.Equal(8, _pulls.Looks);
        Assert.Equal((0L, 1L, 1L, 3L, 1L, 1L, 0L), _pulls.Skips);
        Assert.Contains("pullSkips=0/1/1/3/1/1/0", _pulls.DiagText());
    }

    [Fact]
    public void An_item_read_that_throws_lets_the_game_pull_it()
    {
        Holding(P, Twigs);
        var drop = _world.Drop(Drop, P);
        _pulls.Step(_world, _hold, _ => throw new InvalidOperationException("a game read failed"), _now);
        Assert.Equal(P, drop.Tag);
        Assert.Equal(0, _pulls.Count);
    }

    [Fact]
    public void With_the_choice_in_effect_for_nobody_the_world_is_not_searched()
    {
        Tagged(Drop, Twigs);
        Step();
        Step(5_000);
        Assert.Equal(0, _world.Finds);
        Assert.Equal(P, _world[Drop].Tag);
    }

    [Fact]
    public void A_warmed_pull_scan_does_not_allocate_in_the_mod_loop()
    {
        Holding(P, Twigs);
        Tagged(Drop, Twigs, taggedFor: Other);   // a steady nonempty scan, nothing newly held
        Func<EntityId, uint?> itemOf = _ => Twigs;
        for (var i = 0; i < 100; i++) _pulls.Step(_world, _hold, itemOf, _now);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++) _pulls.Step(_world, _hold, itemOf, _now);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Tagged_again_before_the_override_lands_it_is_released_again_not_added_twice()
    {
        Holding(P, Twigs);
        var drop = Tagged(Drop, Twigs);
        Step();
        Assert.Empty(_world.GameStep(_pulls, room: 0));   // the step's buffer was full: the add waits
        drop.Tag = Other;                                 // and another player's game tagged it meanwhile
        Step();
        Assert.Equal(Drop, drop.Tag);
        Assert.Equal(1, _pulls.Again);
        Assert.Equal(1, _pulls.Stopped);
        Assert.Equal([new EntityId(Drop)], _world.GameStep(_pulls));   // the waiting add goes first, once
        Assert.Equal((byte)1, drop.Override);
    }

    [Fact]
    public void A_changed_filter_clears_the_override_and_a_later_hold_sets_it_again_in_place()
    {
        var p = Holding(P, Twigs);
        var drop = Tagged(Drop, Twigs);
        Step();
        _world.GameStep(_pulls);
        Step(PullHold.RestoreEveryMs);
        Assert.Equal((byte)1, drop.Override);   // still held, the player is near

        p.Filter = Skip(Resin);                 // Twigs are taken now
        _hold.Set(p, on: true);
        Step(PullHold.RestoreEveryMs);
        Assert.Equal((byte)0, drop.Override);   // the game's auto-collect takes it again
        Assert.Equal(1, _pulls.Restored);
        Assert.False(_pulls.Keeps(new EntityId(Drop)));
        Assert.Equal(1, _pulls.Count);          // still ours: set again in place when held again

        drop.Tag = P;                           // the player's game tags it and pulls it: as wanted now
        Step();
        Assert.Equal(P, drop.Tag);

        p.Filter = Skip(Twigs);
        _hold.Set(p, on: true);
        Step();
        Assert.Equal(Drop, drop.Tag);
        Assert.Equal((byte)1, drop.Override);   // set in place, nothing queued
        Assert.Empty(_world.GameStep(_pulls));
        Assert.Equal(2, _pulls.Stopped);
    }

    [Fact]
    public void Turning_the_choice_off_or_leaving_clears_the_override()
    {
        var p = Holding(P, Twigs);
        var q = Holding(Other, Twigs);
        var a = Tagged(101, Twigs);
        var b = Tagged(102, Twigs, taggedFor: Other);
        Step();
        _world.GameStep(_pulls);

        _hold.Set(p, on: false);
        Step(PullHold.RestoreEveryMs);
        Assert.Equal((byte)0, a.Override);
        Assert.Equal((byte)1, b.Override);

        _hold.Left(q.Entity);
        Assert.False(_hold.Any);
        Step(PullHold.RestoreEveryMs);          // nobody holds anything: the restore pass still runs
        Assert.Equal((byte)0, b.Override);
        Assert.Equal(2, _pulls.Restored);
    }

    [Fact]
    public void Walking_off_clears_the_override_and_coming_back_sets_it_again()
    {
        Holding(P, Twigs);
        var drop = Tagged(Drop, Twigs);
        Step();
        _world.GameStep(_pulls);

        _world[P].At = new WorldPosition(PullHold.RestoreMeters - 0.5 + 0.3, 0, 0);
        Step(PullHold.RestoreEveryMs);
        Assert.Equal((byte)1, drop.Override);

        _world[P].At = new WorldPosition(PullHold.RestoreMeters + 1, 0, 0);
        Step(PullHold.RestoreEveryMs - 1);
        Assert.Equal((byte)1, drop.Override);   // looked at again once a second
        Step(1);
        Assert.Equal((byte)0, drop.Override);   // other players' auto-collect may take it now

        _world[P].At = default;
        drop.Tag = P;
        Step();
        Assert.Equal(Drop, drop.Tag);
        Assert.Equal((byte)1, drop.Override);
    }

    [Fact]
    public void A_clear_before_the_add_lands_is_tried_again_at_the_next_look()
    {
        var p = Holding(P, Twigs);
        var drop = Tagged(Drop, Twigs);
        Step();
        _hold.Set(p, on: false);
        Step(PullHold.RestoreEveryMs);
        Assert.Null(drop.Override);
        Assert.True(_pulls.Keeps(new EntityId(Drop)));
        _world.GameStep(_pulls);                // lands set
        Step(PullHold.RestoreEveryMs);
        Assert.Equal((byte)0, drop.Override);
        Assert.Equal(1, _pulls.Restored);
    }

    [Fact]
    public void A_drop_that_is_gone_or_whose_id_is_reused_is_forgotten()
    {
        Holding(P, Twigs);
        Tagged(101, Twigs);
        var reused = Tagged(102, Twigs);
        Step();
        _world.GameStep(_pulls);
        _world.Entities.Remove(new EntityId(101));
        reused.Stamp = 2;
        reused.Override = null;                 // another entity now
        Step(PullHold.RestoreEveryMs);
        Assert.Equal(0, _pulls.Count);
        Assert.Equal(0, _pulls.Restored);

        reused.Tag = P;
        Step();
        Assert.Equal(102u, reused.Tag);         // a new held drop: kept from its pull like the first
        Assert.Equal([new EntityId(102)], _world.GameStep(_pulls));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_waiting_add_cannot_target_a_reused_entity_id(bool bufferWasFull)
    {
        Holding(P, Twigs);
        Tagged(Drop, Twigs);
        Step();
        if (bufferWasFull) Assert.Empty(_world.GameStep(_pulls, room: 0));
        var replacement = _world.Drop(Drop);     // another entity, possibly one the game saves
        replacement.Stamp = 2;
        replacement.NeverSaved = false;

        Assert.Empty(_world.GameStep(_pulls));
        Assert.Null(replacement.Override);
        Assert.Equal(0, _pulls.Added);
    }

    [Fact]
    public void A_failed_pull_scan_still_restores_overrides_after_the_player_walks_off()
    {
        Holding(P, Twigs);
        var drop = Tagged(Drop, Twigs);
        Step();
        _world.GameStep(_pulls);
        _world[P].At = new WorldPosition(20, 0, 0);
        _world.ThrowFind = true;

        Step(PullHold.RestoreEveryMs);   // 0.2.31: a failed scan is counted, not thrown
        Assert.Equal((byte)0, drop.Override);
        Assert.Equal(1, _pulls.QueryFailures);
        Assert.Equal("world.find is gone", _pulls.QueryError);
    }

    // ---------------------------------------------------------------- 0.2.31: drops whose collection was refused

    [Fact]
    public void A_refused_drop_is_kept_even_when_the_scan_fails()
    {
        // IamSky009 (0.2.30, hosted): pullStopped=0 for a whole session while 2,706 collections were refused
        Holding(P, Logs);
        var drop = Tagged(Drop, Logs);
        _world.ThrowFind = true;
        _pulls.Refused(new EntityId(Drop));

        Step();

        Assert.Equal(Drop, drop.Tag);                 // released: area_loot takes the tag off in the coming step
        Assert.Equal(1, _pulls.Stopped);
        Assert.Equal(1, _pulls.QueryFailures);
        Assert.Equal([new EntityId(Drop)], _world.GameStep(_pulls));
        Assert.Null(drop.Tag);
        Assert.Equal((byte)1, drop.Override);         // and the game's auto-collect leaves it from now on
    }

    [Fact]
    public void A_scanned_drop_read_failure_does_not_discard_refused_drops()
    {
        Holding(P, Logs);
        Tagged(99, Logs);
        _world.ThrowPuller = new EntityId(99);
        var drop = Tagged(Drop, Logs);
        _pulls.Refused(new EntityId(Drop));

        Step();

        Assert.Equal(Drop, drop.Tag);
        Assert.Equal(1, _pulls.Stopped);
        Assert.Equal(1, _pulls.QueryFailures);
        Assert.Equal("the drop's pull tag cannot be read", _pulls.QueryError);
        Assert.Equal([new EntityId(Drop)], _world.GameStep(_pulls));
        Assert.Equal((byte)1, drop.Override);
    }

    [Fact]
    public void A_refused_drop_read_failure_does_not_discard_later_refused_drops()
    {
        Holding(P, Logs);
        Tagged(99, Logs);
        _world.ThrowPuller = new EntityId(99);
        _world.ThrowFind = true;
        var drop = Tagged(Drop, Logs);
        _pulls.Refused(new EntityId(99));
        _pulls.Refused(new EntityId(Drop));

        Assert.Throws<InvalidOperationException>(() => Step());   // still reported to the server's rate-limited logger

        Assert.Equal(Drop, drop.Tag);
        Assert.Equal(1, _pulls.Stopped);
        Assert.Equal(1, _pulls.QueryFailures);                    // the failed query, not the refused-drop read
        Assert.Equal([new EntityId(Drop)], _world.GameStep(_pulls));
        Assert.Equal((byte)1, drop.Override);
        var looks = _pulls.Looks;
        _world.ThrowPuller = EntityId.None;
        Step();
        Assert.Equal(looks, _pulls.Looks);   // even the failed hand-off was drained
    }

    [Fact]
    public void A_refused_drop_the_scan_also_found_is_kept_once()
    {
        Holding(P, Logs);
        var drop = Tagged(Drop, Logs);
        _pulls.Refused(new EntityId(Drop));
        _pulls.Refused(new EntityId(Drop));           // refused again in the same step: asked once

        Step();

        Assert.Equal(1, _pulls.Asked);
        Assert.Equal(2, _pulls.Looks);                // the scan's look, then the asked one: its tag names itself now
        Assert.Equal(1, _pulls.Stopped);
        Assert.Equal(1, _world.Releases);
        Assert.Equal([new EntityId(Drop)], _world.GameStep(_pulls));
        Assert.Null(drop.Tag);
        Assert.Equal((byte)1, drop.Override);
    }

    [Fact]
    public void Refused_drops_are_looked_at_in_the_next_step_only()
    {
        var drop = Tagged(Drop, Logs);
        _world.ThrowFind = true;
        _pulls.Refused(new EntityId(Drop));
        Step();                                       // nobody holds anything: the asked drop is dropped
        Holding(P, Logs);
        Step();
        Assert.Equal(P, drop.Tag);
        Assert.Equal(0, _pulls.Looks);
        Assert.Equal(0, _pulls.Stopped);
    }

    [Fact]
    public void A_refused_drop_without_a_tag_is_counted_and_left()
    {
        Holding(P, Logs);
        _items[new EntityId(Drop)] = Logs;
        _world.Drop(Drop, taggedFor: null);
        _pulls.Refused(new EntityId(Drop));
        Step();
        Assert.Equal(0, _pulls.Stopped);
        Assert.Equal(1, _pulls.Skips.Untagged);
    }

    [Theory]
    [InlineData("otherPlayer")]
    [InlineData("taken")]
    [InlineData("saved")]
    [InlineData("ownOverride")]
    [InlineData("noStamp")]
    [InlineData("untagged")]
    [InlineData("gone")]
    [InlineData("reused")]
    [InlineData("off")]
    [InlineData("filterChanged")]
    [InlineData("noItem")]
    [InlineData("noRelease")]
    public void Refused_drops_still_pass_every_safety_gate_and_are_not_retried(string why)
    {
        var p = Holding(P, Twigs);
        var drop = Tagged(Drop, Twigs);
        _world.ThrowFind = true;
        _pulls.Refused(new EntityId(Drop));
        switch (why)
        {
            case "otherPlayer": drop.Tag = Other; break;
            case "taken": _items[new EntityId(Drop)] = Logs; break;
            case "saved": drop.NeverSaved = false; break;
            case "ownOverride": drop.Override = 0; break;
            case "noStamp": drop.Stamp = 0; break;
            case "untagged": drop.Tag = null; break;
            case "gone": _world.Entities.Remove(new EntityId(Drop)); break;
            case "reused":
                drop = _world.Drop(Drop, P);
                drop.Stamp = 2;
                drop.Override = 0;   // the new entity's override is not ours
                break;
            case "off": _hold.Set(p, on: false); break;
            case "filterChanged": p.Filter = Skip(Resin); _hold.Set(p, on: true); break;
            case "noItem": _items.Remove(new EntityId(Drop)); break;
            case "noRelease": _world.RefuseRelease = true; break;
        }
        var tag = drop.Tag;
        var own = drop.Override;

        Step();

        Assert.Equal(tag, drop.Tag);
        Assert.Equal(own, drop.Override);
        Assert.Equal(0, _world.Releases);
        Assert.Equal(0, _pulls.Stopped);
        Assert.Equal(0, _pulls.Count);
        Assert.Empty(_world.GameStep(_pulls));
        Assert.Equal(why == "noRelease" ? 1L : 0L, _pulls.Skips.NoRelease);

        // Make the id eligible again, with the scan still failing: the hand-off must already be gone.
        _world.RefuseRelease = false;
        _world.Drop(Drop, P);
        _items[new EntityId(Drop)] = Twigs;
        p.Filter = Skip(Twigs);
        _hold.Set(p, on: true);
        Step();
        Assert.Equal(0, _world.Releases);
        Assert.Empty(_world.GameStep(_pulls));
    }

    [Fact]
    public void A_refused_drop_taken_by_hand_is_forgotten_even_with_a_failed_scan()
    {
        Holding(P, Logs);
        Tagged(Drop, Logs);
        _world.ThrowFind = true;
        _pulls.Refused(new EntityId(Drop));
        Step();
        _world.GameStep(_pulls);
        _world.Entities.Remove(new EntityId(Drop));   // E can take an excluded drop

        Step(PullHold.RestoreEveryMs);

        Assert.Equal(0, _pulls.Count);
        Assert.Empty(_world.GameStep(_pulls));
    }

    [Fact]
    public void At_most_MaxAsked_refused_drops_wait_for_a_step()
    {
        Holding(P, Logs);
        _world.ThrowFind = true;
        for (uint i = 0; i < PullHold.MaxAsked + 44; i++)
        {
            Tagged(1_000 + i, Logs);
            _pulls.Refused(new EntityId(1_000 + i));
        }
        _pulls.Refused(EntityId.None);
        Assert.Equal(PullHold.MaxAsked, _pulls.Asked);

        Step();
        Assert.Equal(PullHold.MaxAsked, _pulls.Looks);
        Assert.Equal(PullHold.MaxAsked, _pulls.Stopped);
        Assert.Equal(PullHold.MaxAsked, _world.GameStep(_pulls).Count);
        Step();
        Assert.Equal(PullHold.MaxAsked, _pulls.Looks);   // no overflow or old hand-offs carried into the next step
        Assert.Empty(_world.GameStep(_pulls));
    }

    [Fact]
    public void A_warmed_step_with_refused_drops_does_not_allocate_in_the_mod_loop()
    {
        Holding(P, Twigs);
        Tagged(Drop, Twigs, taggedFor: Other);
        Func<EntityId, uint?> itemOf = _ => Twigs;
        for (var i = 0; i < 100; i++)
        {
            _pulls.Refused(new EntityId(Drop));
            _pulls.Step(_world, _hold, itemOf, _now);
        }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            _pulls.Refused(new EntityId(Drop));
            _pulls.Step(_world, _hold, itemOf, _now);
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Never_saved_comes_from_Kiln_or_from_the_game_s_own_template_data()
    {
        var logs = Guid.NewGuid();
        var chest = Guid.NewGuid();
        var facts = new GameFacts(
        [
            new TemplateFacts(logs, "LootPickup_Gravity_Wood_Loose", "LootPickup", ["DoNotSave", "PickupItem", "SpawnTime"],
                new Dictionary<string, string>(), [], []),
            new TemplateFacts(chest, "LootChest_Random_wood", "Container", ["DefaultInventory"], new Dictionary<string, string>(), [], []),
        ], []);
        var reads = 0;
        var world = new KilnPullWorld(() => { reads++; return facts; });

        Assert.True(world.NeverSaved(null, logs));    // Kiln does not know the flag: the game's data says DoNotSave
        Assert.True(world.NeverSaved(false, logs));
        Assert.False(world.NeverSaved(null, chest));
        Assert.True(world.NeverSaved(true, chest));   // Kiln's flag alone is enough
        Assert.False(world.NeverSaved(null, Guid.NewGuid()));
        Assert.False(new KilnPullWorld(() => null).NeverSaved(null, logs));   // no game data yet: fails closed
        Assert.Equal([logs], PullHold.NeverSavedTemplates(facts));
    }

    [Fact]
    public void An_id_reused_while_still_kept_counts_as_a_new_drop()
    {
        Holding(P, Twigs);
        var drop = Tagged(Drop, Twigs);
        Step();
        _world.GameStep(_pulls);
        drop.Stamp = 2;
        drop.Override = 0;                      // the new entity has an override of its own
        drop.Tag = P;
        Step();
        Assert.Equal(P, drop.Tag);              // not ours: left to the game
        Assert.Equal(0, _pulls.Count);
    }

    [Fact]
    public void Unloading_the_mod_clears_every_override_it_set_and_drops_the_waiting_adds()
    {
        Holding(P, Twigs);
        var landed = Tagged(101, Twigs);
        Step();
        _world.GameStep(_pulls);
        var waiting = Tagged(102, Twigs);
        Step();

        _pulls.ReleaseAll(_world);

        Assert.Equal((byte)0, landed.Override);
        Assert.Empty(_world.GameStep(_pulls));
        Assert.Null(waiting.Override);
        Assert.Equal(0, _pulls.Count);
    }

    [Fact]
    public void A_world_stop_forgets_everything_including_a_waiting_add()
    {
        Holding(P, Twigs);
        Tagged(101, Twigs);
        Tagged(102, Twigs);
        Step();
        Assert.Single(_world.GameStep(_pulls, room: 1));   // one waits for the next step

        _pulls.Clear();

        Assert.Empty(_world.GameStep(_pulls));
        Assert.Equal(0, _pulls.Count);
        Assert.Equal(0, _pulls.Stopped);
        Assert.Equal(0, _pulls.Added);
        Assert.Null(_pulls.Fault);
    }

    [Fact]
    public void Adds_go_in_order_and_a_full_buffer_retries_the_same_one_first()
    {
        Holding(P, Twigs);
        foreach (var id in new uint[] { 101, 102, 103 }) Tagged(id, Twigs);
        Step();
        Assert.Equal([new EntityId(101)], _world.GameStep(_pulls, room: 1));
        Assert.Equal([new EntityId(102), new EntityId(103)], _world.GameStep(_pulls));   // the refused one first
        Assert.Equal(3, _pulls.Added);
        Assert.All(new uint[] { 101, 102, 103 }, id => Assert.Equal((byte)1, _world[id].Override));
    }

    [Fact]
    public void After_the_program_faults_no_new_drop_is_kept_but_what_was_kept_is_still_cleared()
    {
        var p = Holding(P, Twigs);
        var kept = Tagged(101, Twigs);
        Step();
        _world.GameStep(_pulls);
        typeof(PullHold).GetField("_fault", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(_pulls, "it threw");
        var later = Tagged(102, Twigs);
        Step();
        Assert.Equal(P, later.Tag);             // 0.2.29's behaviour: pulled, its collection still refused
        _hold.Set(p, on: false);
        Step(PullHold.RestoreEveryMs);
        Assert.Equal((byte)0, kept.Override);
    }

    [Fact]
    public void The_kiln_log_lines_say_what_works()
    {
        var on = PullHold.WorksLine(true, null);
        Assert.Contains("stay where they fall", on);
        Assert.Contains("E still takes it", on);
        var off = PullHold.WorksLine(false, "kiln.world: off");
        Assert.Contains("(kiln.world: off)", off);
        Assert.Contains("never collected", off);
        Assert.Contains("no reason given", PullHold.WorksLine(false, null));
    }

    [Fact]
    public void The_program_is_declared_as_a_host_only_system_program_under_its_key()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "kiln.programs.json"))) root = Path.GetDirectoryName(root)!;
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "kiln.programs.json")));
        Assert.Equal(1, doc.RootElement.GetProperty("format").GetInt32());
        var programs = doc.RootElement.GetProperty("programs");
        Assert.Single(programs.EnumerateObject());
        var program = programs.GetProperty(PullHold.ProgramKey);
        Assert.Equal(new[] { "system", "hostOnly" }, program.GetProperty("flags").EnumerateArray().Select(f => f.GetString()!));
        Assert.Equal(new[] { "SpawnTime" }, program.GetProperty("otherRead").EnumerateArray().Select(f => f.GetString()!));
        Assert.Equal(2, program.EnumerateObject().Count());   // no entity lists: a system program
    }
}

public sealed class PullQueryMod : Mod
{
    public override void OnLoad() { }
}

public sealed class PullHoldServerTests
{
    [Fact]
    public void An_unknown_template_is_not_treated_as_never_saved_from_a_runtime_tag_alone()
    {
        using var kiln = new KilnHarness();
        var drop = kiln.Entities.Create();
        kiln.Entities.SetBytes(drop, "DoNotSave", new byte[] { 1 });
        Assert.False(kiln.Run(() => new KilnPullWorld().NeverSaved(drop)));
    }

    [Fact]
    public void The_real_query_adapter_grows_and_returns_only_current_area_loot_entities()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<PullQueryMod>(new ModManifest("pull-query"));
        kiln.Step();
        var drops = new List<EntityId>();
        for (var i = 0; i < 150; i++)
        {
            var drop = kiln.Entities.Create();
            kiln.Entities.SetBytes(drop, "AreaLoot", BitConverter.GetBytes(16u));
            drops.Add(drop);
        }
        kiln.Entities.Create();   // not tagged
        kiln.As(mod, () =>
        {
            var world = new KilnPullWorld();
            Assert.Equal(drops.OrderBy(d => d.Value), world.Pulled().ToArray());
            Assert.Equal(drops.OrderBy(d => d.Value), world.Pulled().ToArray());
        });
    }

    private const System.Reflection.BindingFlags PrivateInstance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    private static void Set(LootServer server, string name, object? value) =>
        typeof(LootServer).GetField(name, PrivateInstance)!.SetValue(server, value);

    private static T Get<T>(LootServer server, string name) =>
        (T)typeof(LootServer).GetField(name, PrivateInstance)!.GetValue(server)!;

    private static T Handler<T>(LootServer server, string name) where T : Delegate =>
        typeof(LootServer).GetMethod(name, PrivateInstance)!.CreateDelegate<T>(server);

    private sealed class Binding : IDisposable
    {
        public int Disposed;
        public void Dispose() => Disposed++;
    }

    [Fact]
    public void The_server_keeps_a_held_drop_from_its_pull_by_the_loop_s_own_item_read()
    {
        // the loop's fixture: Twigs = 1 (skipped); LoopRig.Twig is a ground pickup whose template gives Twigs
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        var twig = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 1);
        var apple = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 6);
        var world = new FakePullWorld();
        world.Player(rig.Player.Value);
        world.Drop(twig.Id.Value, rig.Player.Value);
        world.Drop(apple.Id.Value, rig.Player.Value);
        var server = new LootServer(new Data());
        var hold = new PickupHold(_ => { });
        hold.Set(rig.Loop.Players[rig.Player], on: true);
        var pulls = new PullHold();
        Set(server, "_hold", hold);
        Set(server, "_pulls", pulls);
        Set(server, "_pullWorld", world);
        Set(server, "_pullBinding", new Binding());
        Set(server, "_pullItemOf", (Func<EntityId, uint?>)rig.Loop.HandPickupItem);

        Handler<Action>(server, "PullStep")();

        Assert.Equal(twig.Id.Value, world[twig.Id.Value].Tag);
        Assert.Equal(rig.Player.Value, world[apple.Id.Value].Tag);   // an apple is taken: pulled as before
        Assert.Equal([twig.Id], world.GameStep(pulls));
    }

    [Fact]
    public void Without_a_bound_program_the_server_leaves_every_pull_alone()
    {
        var world = new FakePullWorld();
        world.Player(16);
        world.Drop(100, 16);
        var server = new LootServer(new Data());
        var hold = new PickupHold(_ => { });
        hold.Set(new PlayerLoot(new EntityId(16), new FakeClock())
            { Filter = ItemFilter.SkipOnly(new IgnoreList("", ItemTable.Empty()).WithIds([1])) }, on: true);
        Set(server, "_hold", hold);
        Set(server, "_pullWorld", world);
        Set(server, "_pullItemOf", (Func<EntityId, uint?>)(_ => 1));

        Handler<Action>(server, "PullStep")();

        Assert.Equal(0, world.Finds);
        Assert.Equal(16u, world[100].Tag);
    }

    [Fact]
    public void A_failing_world_read_never_faults_the_tick()
    {
        var server = new LootServer(new Data());
        var hold = new PickupHold(_ => { });
        hold.Set(new PlayerLoot(new EntityId(16), new FakeClock())
            { Filter = ItemFilter.SkipOnly(new IgnoreList("", ItemTable.Empty()).WithIds([1])) }, on: true);
        var pulls = new PullHold();
        Set(server, "_hold", hold);
        Set(server, "_pulls", pulls);
        Set(server, "_pullWorld", new ThrowingWorld());
        Set(server, "_pullBinding", new Binding());
        Set(server, "_pullItemOf", (Func<EntityId, uint?>)(_ => 1));

        Handler<Action>(server, "PullStep")();   // the scan fails: counted and said once, the step goes on
        Assert.True(Get<bool>(server, "_pullQuerySaid"));
        Assert.Equal(0, Get<long>(server, "_nextPullErrorLog"));
        pulls.Refused(new EntityId(100));        // a refused drop whose reads throw
        Handler<Action>(server, "PullStep")();

        Assert.True(Get<long>(server, "_nextPullErrorLog") > 0);
        Assert.Equal(2, pulls.QueryFailures);
    }

    [Fact]
    public void A_failed_hand_off_still_reports_the_first_scan_failure()
    {
        var server = new LootServer(new Data());
        var hold = new PickupHold(_ => { });
        hold.Set(new PlayerLoot(new EntityId(16), new FakeClock())
            { Filter = ItemFilter.SkipOnly(new IgnoreList("", ItemTable.Empty()).WithIds([1])) }, on: true);
        var pulls = new PullHold();
        Set(server, "_hold", hold);
        Set(server, "_pulls", pulls);
        Set(server, "_pullWorld", new ThrowingWorld());
        Set(server, "_pullBinding", new Binding());
        Set(server, "_pullItemOf", (Func<EntityId, uint?>)(_ => 1));
        pulls.Refused(new EntityId(100));

        Handler<Action>(server, "PullStep")();

        Assert.True(Get<bool>(server, "_pullQuerySaid"));
        var nextError = Get<long>(server, "_nextPullErrorLog");
        Assert.True(nextError > 0);
        pulls.Refused(new EntityId(100));
        Handler<Action>(server, "PullStep")();
        Assert.Equal(nextError, Get<long>(server, "_nextPullErrorLog"));   // the repeated read error stays rate-limited
        Assert.Equal(2, pulls.QueryFailures);

        Handler<Action>(server, "StopPulls")();
        Assert.False(Get<bool>(server, "_pullQuerySaid"));
        Assert.Null(pulls.QueryError);
        Assert.Equal(0, pulls.QueryFailures);
    }

    [Fact]
    public void A_refused_collection_hands_the_drop_to_the_pull_hold_even_without_the_scan()
    {
        // 0.2.31: the refusal (0.2.29) now also keeps the refused drop in place, as IamSky009's logs and stones were not
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        var twig = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 1);
        var world = new FakePullWorld { ThrowFind = true };
        world.Player(rig.Player.Value);
        world.Drop(twig.Id.Value, rig.Player.Value);
        var server = new LootServer(new Data());
        var hold = new PickupHold(_ => { });
        hold.Set(rig.Loop.Players[rig.Player], on: true);
        var pulls = new PullHold();
        Set(server, "_loop", rig.Loop);
        Set(server, "_hold", hold);
        Set(server, "_pulls", pulls);
        Set(server, "_pullWorld", world);
        Set(server, "_pullBinding", new Binding());
        Set(server, "_pullItemOf", (Func<EntityId, uint?>)rig.Loop.HandPickupItem);

        var collect = Loot(rig.Player, twig.Id, offer: 0, bypass: true);   // the game's auto-collect
        Handler<Action<LootEvent>>(server, "OnLoot")(collect);
        Assert.True(collect.Canceled);
        Assert.Equal(1, pulls.Asked);

        Handler<Action>(server, "PullStep")();

        Assert.Equal(twig.Id.Value, world[twig.Id.Value].Tag);   // released instead of pulled
        Assert.Equal([twig.Id], world.GameStep(pulls));
        Assert.Equal((byte)1, world[twig.Id.Value].Override);
    }

    [Fact]
    public void Without_a_bound_program_a_refusal_hands_nothing_over()
    {
        var rig = new LoopRig(s => s.SkipList = "=Twigs");
        var twig = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 1);
        var server = new LootServer(new Data());
        var hold = new PickupHold(_ => { });
        hold.Set(rig.Loop.Players[rig.Player], on: true);
        var pulls = new PullHold();
        Set(server, "_loop", rig.Loop);
        Set(server, "_hold", hold);
        Set(server, "_pulls", pulls);

        var collect = Loot(rig.Player, twig.Id, offer: 0, bypass: true);
        Handler<Action<LootEvent>>(server, "OnLoot")(collect);

        Assert.True(collect.Canceled);            // 0.2.29's refusal stays
        Assert.Equal(0, pulls.Asked);
    }

    private static LootEvent Loot(EntityId guest, EntityId host, uint offer, bool bypass)
    {
        var e = new LootEvent();
        void Init(string name, object value) => typeof(LootEvent).GetProperty(name)!.SetValue(e, value);
        Init(nameof(LootEvent.Guest), guest);
        Init(nameof(LootEvent.Host), host);
        Init(nameof(LootEvent.OfferId), offer);
        Init(nameof(LootEvent.BypassInteraction), bypass);
        return e;
    }

    [Fact]
    public void Unloading_the_mod_clears_the_overrides_then_unbinds_the_program()
    {
        var world = new FakePullWorld();
        world.Player(16);
        var drop = world.Drop(100, 16);
        var server = new LootServer(new Data());
        var hold = new PickupHold(_ => { });
        hold.Set(new PlayerLoot(new EntityId(16), new FakeClock())
            { Filter = ItemFilter.SkipOnly(new IgnoreList("", ItemTable.Empty()).WithIds([1])) }, on: true);
        var pulls = new PullHold();
        pulls.Step(world, hold, _ => 1, 1_000);
        world.GameStep(pulls);
        Assert.Equal((byte)1, drop.Override);
        var binding = new Binding();
        Set(server, "_hold", hold);
        Set(server, "_pulls", pulls);
        Set(server, "_pullWorld", world);
        Set(server, "_pullBinding", binding);
        Set(server, "_started", true);
        Set(server, "_running", true);

        server.Stop();

        Assert.Equal((byte)0, drop.Override);
        Assert.Equal(1, binding.Disposed);
        Assert.Null(Get<IDisposable?>(server, "_pullBinding"));
        Assert.Equal(0, pulls.Count);
    }

    private sealed class ThrowingWorld : PullHold.IWorld
    {
        public ReadOnlySpan<EntityId> Pulled() => throw new InvalidOperationException("world.find is gone");
        public bool TryPuller(EntityId drop, out EntityId player) => throw new InvalidOperationException();
        public long Stamp(EntityId entity) => throw new InvalidOperationException();
        public bool NeverSaved(EntityId drop) => throw new InvalidOperationException();
        public bool HasOverride(EntityId drop) => throw new InvalidOperationException();
        public bool Release(EntityId drop) => throw new InvalidOperationException();
        public bool SetExclude(EntityId drop, bool exclude) => throw new InvalidOperationException();
        public bool TryPosition(EntityId entity, out WorldPosition at) => throw new InvalidOperationException();
    }
}
