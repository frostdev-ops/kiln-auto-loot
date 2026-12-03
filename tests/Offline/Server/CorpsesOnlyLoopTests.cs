// SPDX-License-Identifier: MIT
// "Loot corpses only" in the loop (0.2.20, asked by p0nx77): corpses and dead enemies are emptied, what a defeated enemy
// drops is taken (an orb only enemies drop always; a generic drop that trees and barrels drop too only where an enemy
// fell), bosses follow the bosses switch and elites the elites switch (0.2.26), and nothing else is looted or smashed. Off again, the player's own switches
// decide as before.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class CorpsesOnlyLoopTests
{
    private static readonly string[] Pickup = [];

    // an orb only enemies drop (the fog nest drone's Archaic Essence), and the generic drop the Shroud's heavies leave,
    // which trees and barrels drop too
    private static readonly Guid Orb = new("11111111-0000-0000-0000-000000000016");
    private static readonly Guid SharedDrop = new("11111111-0000-0000-0000-000000000017");

    private static TemplateTable Templates() => TemplateTable.Parse(new StringReader(LoopRig.TemplatesText +
        "11111111-0000-0000-0000-000000000016\tground\tfromenemy\tLootPickup_Gravity_FogNestResource_Test\t1\n" +
        "11111111-0000-0000-0000-000000000017\tground\tgeneric,maybeenemy\tBase_LootPickup_Generic_Gravity_Enemy_Test\t\n"));

    private static LoopRig Rig(Action<PersonalSettings>? more = null) => new(s =>
    {
        s.CorpsesOnly = true;
        s.OpenDelay = 0;
        s.Fish = s.AnimalProduce = true;   // every group on: corpses only decides
        more?.Invoke(s);
    }, templates: Templates());

    private static FakeEntity Corpse(LoopRig rig, Guid template, double x, bool dead = false)
    {
        var e = rig.Game.Add(template, x, LoopRig.OfferInv);
        e.Offer = new Offer(true, false, 5);
        e.Slots = [new ContainerSlot(1, 2, 1)];
        e.Dead = dead;
        return e;
    }

    private static EntityId[] Taken(LoopRig rig) =>
        rig.Game.Loots.Select(l => l.Host).Concat(rig.Game.Interacts.Select(i => i.Host)).Concat(rig.Game.Moves.Select(m => m.From))
            .Distinct().ToArray();

    [Fact]
    public void Only_the_corpse_is_looted_and_nothing_else_around_it()
    {
        var rig = Rig();
        var corpse = Corpse(rig, LoopRig.Corpse, 6);
        rig.Game.Add(LoopRig.Twig, 2, Pickup, pickupItem: 1);
        rig.Game.Add(LoopRig.Generic, 2.5, Pickup, pickupItem: 7);           // a barrel's drop, no enemy near
        rig.Game.Add(LoopRig.Mushroom, 3, LoopRig.OfferInv, pickupItem: 6).Offer = new Offer(true, false, 2);
        rig.Game.Add(LoopRig.Bush, 3.5, [LootLoop.OfferComponent]).Offer = new Offer(true, false, 3);
        Corpse(rig, LoopRig.Chest, 4);
        rig.Game.Add(LoopRig.Frogs, 4.5, Pickup, pickupItem: 0);
        rig.Game.Add(LoopRig.Fish, 5, Pickup, pickupItem: 50);
        rig.Game.Add(LoopRig.Crop, 5.5, [LootLoop.OfferComponent]).Offer = new Offer(true, false, 4);
        rig.ScanFor(3000);
        Assert.Equal([corpse.Id], Taken(rig));
        Assert.True(rig.Loop.Counters.GroupOff > 0);
    }

    [Fact]
    public void Corpses_are_emptied_with_the_corpse_switch_off_too_and_dead_enemies_as_well()
    {
        var rig = Rig(s => s.Corpses = false);
        var corpse = Corpse(rig, LoopRig.Corpse, 3);
        var dead = Corpse(rig, LoopRig.Enemy, 5, dead: true);
        var living = Corpse(rig, LoopRig.Enemy, 7);
        rig.ScanFor(3000);
        Assert.Contains(corpse.Id, Taken(rig));
        Assert.Contains(dead.Id, Taken(rig));
        Assert.DoesNotContain(living.Id, Taken(rig));
    }

    [Fact]
    public void A_generic_drop_where_an_enemy_fell_is_its_own_one_elsewhere_stays()
    {
        var rig = Rig();
        Corpse(rig, LoopRig.Enemy, 3, dead: true);
        var near = rig.Game.Add(SharedDrop, 4.5, Pickup, pickupItem: 7);     // 1.5 m from the dead enemy
        var far = rig.Game.Add(SharedDrop, 13, Pickup, pickupItem: 7);       // 10 m from it: a tree's or barrel's
        rig.ScanFor(3000);
        Assert.Contains(near.Id, Taken(rig));
        Assert.DoesNotContain(far.Id, Taken(rig));
    }

    [Fact]
    public void The_drop_stays_its_enemys_after_the_corpse_is_gone()
    {
        var rig = Rig();
        var corpse = Corpse(rig, LoopRig.Corpse, 3);
        rig.ScanAfter(100);                    // the loop has seen where the enemy fell
        rig.Game.Remove(corpse);               // emptied and gone
        var drop = rig.Game.Add(SharedDrop, 3.5, Pickup, pickupItem: 7);
        rig.ScanFor(1000);
        Assert.Contains(drop.Id, Taken(rig));
        // long after, a new drop at the same place is no enemy's any more
        rig.Game.Clear();
        rig.Game.Remove(drop);
        rig.ScanFor(FallenEnemies.MemoryMs + 1000, step: 5000);
        var later = rig.Game.Add(SharedDrop, 3.5, Pickup, pickupItem: 7);
        rig.ScanFor(1000);
        Assert.DoesNotContain(later.Id, Taken(rig));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void A_boss_corpse_follows_bosses_and_an_elite_corpse_elites_with_their_drops(bool bosses, bool elites)
    {
        var rig = Rig(s => { s.Bosses = bosses; s.Elites = elites; });
        // far enough apart that each drop is its own enemy's (FallenEnemies.NearMeters)
        var boss = Corpse(rig, LoopRig.BossCorpse, 2);
        var bossDrop = rig.Game.Add(SharedDrop, 3, Pickup, pickupItem: 7);
        var elite = Corpse(rig, LoopRig.EliteCorpse, 13);
        var eliteDrop = rig.Game.Add(SharedDrop, 14, Pickup, pickupItem: 7);
        rig.ScanFor(3000);
        Assert.Equal(bosses, Taken(rig).Contains(boss.Id));
        Assert.Equal(bosses, Taken(rig).Contains(bossDrop.Id));
        Assert.Equal(elites, Taken(rig).Contains(elite.Id));
        Assert.Equal(elites, Taken(rig).Contains(eliteDrop.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_nearer_boss_is_seen_before_any_shared_drop_is_taken(bool budgeted)
    {
        var rig = Rig(s => s.Bosses = s.Elites = false);
        var normal = Corpse(rig, LoopRig.Corpse, 5);
        var drop = rig.Game.Add(SharedDrop, 9, Pickup, pickupItem: 7);
        var boss = Corpse(rig, LoopRig.EliteCorpse, 10);
        // Target order is normal, drop, boss. The closest source to the drop is nevertheless the boss.
        // Discovery must finish before any irreversible pickup, also when it spans server steps.
        if (budgeted)
        {
            rig.Game.InspectCostMicros = 1500;
            for (var i = 0; i < 100; i++) rig.StepAfter();
        }
        else rig.ScanAfter(100);
        Assert.Contains(normal.Id, Taken(rig));
        Assert.DoesNotContain(boss.Id, Taken(rig));
        Assert.DoesNotContain(drop.Id, Taken(rig));
    }

    [Fact]
    public void Turning_corpses_only_on_during_preparation_still_respects_the_nearest_boss()
    {
        var rig = Rig(s => { s.CorpsesOnly = false; s.Bosses = s.Elites = false; });
        var normal = Corpse(rig, LoopRig.Corpse, 5);
        var drop = rig.Game.Add(SharedDrop, 9, Pickup, pickupItem: 7);
        Corpse(rig, LoopRig.EliteCorpse, 10);
        rig.Game.FindCostMicros = LootLoop.StepBudgetMicros;
        rig.StepAfter();   // discovery started with the old settings and used this step's budget
        Assert.Empty(Taken(rig));
        var on = rig.Loop.SettingsOf(rig.Player).Clone();
        on.CorpsesOnly = true;
        rig.Loop.SetPersonal(rig.Player, on);
        for (var i = 0; i < 100; i++) rig.StepAfter();
        Assert.Contains(normal.Id, Taken(rig));   // the next fully prepared scan still loots normally
        Assert.DoesNotContain(drop.Id, Taken(rig));
    }

    [Fact]
    public void An_orb_only_enemies_drop_is_taken_with_no_corpse_in_sight()
    {
        var rig = Rig(s => s.GroundLoot = false);
        var orb = rig.Game.Add(Orb, 3, Pickup, pickupItem: 1);
        rig.ScanFor(1000);
        Assert.Equal([orb.Id], Taken(rig));
    }

    [Fact]
    public void Off_again_the_players_own_switches_decide_as_before()
    {
        var rig = Rig(s => { s.Chests = false; s.Stones = false; });
        var twig = rig.Game.Add(LoopRig.Twig, 2, Pickup, pickupItem: 1);
        var chest = Corpse(rig, LoopRig.Chest, 4);
        var drop = rig.Game.Add(SharedDrop, 10, Pickup, pickupItem: 7);
        rig.ScanFor(2000);
        Assert.Empty(Taken(rig));
        var kept = rig.Loop.SettingsOf(rig.Player);
        Assert.True(kept.CorpsesOnly);
        Assert.False(kept.Chests);
        Assert.True(kept.GroundLoot);

        var off = kept.Clone();
        off.CorpsesOnly = false;
        rig.Loop.SetPersonal(rig.Player, off);
        rig.ScanFor(2000);
        Assert.Contains(twig.Id, Taken(rig));
        Assert.Contains(drop.Id, Taken(rig));         // ground loot again, as the player had it
        Assert.DoesNotContain(chest.Id, Taken(rig));  // chests stay off, as the player had them
    }

    [Fact]
    public void Nothing_is_smashed_or_cut_down()
    {
        var s = new PersonalSettings { CorpsesOnly = true, Smash = true, SmashBuildables = true, FellTrees = true, SmashHives = true };
        Assert.True(SmashSwitches.Of(s, new ServerLimits()).Off);
        s.CorpsesOnly = false;
        Assert.False(SmashSwitches.Of(s, new ServerLimits()).Off);
    }

    [Fact]
    public void Where_enemies_fell_the_nearest_decides_and_old_places_go()
    {
        var f = new FallenEnemies();
        Assert.Equal(DropSource.None, f.Near(new WorldPosition(0, 0, 0)));
        f.Seen(1, new WorldPosition(0, 0, 0), DropSource.Boss, nowMs: 0);
        f.Seen(2, new WorldPosition(5, 0, 0), DropSource.Enemy, nowMs: 0);
        f.Seen(3, new WorldPosition(-20, 0, 0), DropSource.Elite, nowMs: 0);
        Assert.Equal(DropSource.Boss, f.Near(new WorldPosition(1, 0, 0)));
        Assert.Equal(DropSource.Enemy, f.Near(new WorldPosition(4, 0, 0)));
        Assert.Equal(DropSource.Elite, f.Near(new WorldPosition(-19, 0, 0)));
        Assert.Equal(DropSource.None, f.Near(new WorldPosition(5 + FallenEnemies.NearMeters + 0.5, 0, 0)));
        f.Seen(2, new WorldPosition(5, 0, 0), DropSource.Enemy, nowMs: 100_000);   // seen again
        f.Forget(FallenEnemies.MemoryMs + 1);
        Assert.Equal(1, f.Count);
        Assert.Equal(DropSource.Enemy, f.Near(new WorldPosition(1, 0, 0)));
        for (ulong k = 10; k < 10 + FallenEnemies.MaxPlaces + 5; k++) f.Seen(k, new WorldPosition(100, 0, 0), DropSource.Enemy, 200_000 + (long)k);
        Assert.Equal(FallenEnemies.MaxPlaces, f.Count);
    }
}
