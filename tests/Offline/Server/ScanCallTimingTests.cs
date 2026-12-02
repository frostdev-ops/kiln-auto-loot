// SPDX-License-Identifier: MIT
// The targets' game calls, timed one by one (0.2.22). HadToRegister's 0.2.20 game (2026-12-02) held one server step
// 2772 ms in "the target rules and game reads" with 24 targets looked at, and the line could not say which call it was.
using Kiln;
using KilnAutoLoot.Server;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class ScanCallTimingTests
{
    [Fact]
    public void A_slow_game_call_among_the_targets_is_named_in_the_slow_scan_line_with_its_entity()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);   // "Only what I can see" is on by default: one ray per target
        for (var i = 0; i < 5; i++) rig.Game.Add(LoopRig.Unknown, 3 + i, [], pickupItem: 1);
        var twig = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        rig.Game.SightCostMicros = 2_772_000;   // the one call that held the step (a disk stall, a lock)
        rig.StepAfter(200);
        var line = Assert.Single(rig.KeyLines, l => l.StartsWith("slow scan:", StringComparison.Ordinal));
        Assert.Contains("most in the target rules and game reads (2772 ms)", line);
        Assert.Contains($"slowest game call LineOfSight 2772 ms (entity {twig.Id.Value})", line);
        Assert.Contains("by call: LineOfSight 2772 ms x1", line);
    }

    [Fact]
    public void The_counter_logs_timing_line_gets_the_targets_calls_of_its_window_then_starts_again()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        var twig = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        rig.Game.SightCostMicros = 700;
        rig.StepAfter(200);
        var text = rig.Loop.CallsText();
        Assert.StartsWith(" | target calls: LineOfSight 700 us x1", text);
        Assert.Contains($"slowest LineOfSight 700 us (entity {twig.Id.Value})", text);
        Assert.Equal("", rig.Loop.CallsText());
    }

    [Fact]
    public void Discovery_calls_are_not_counted_as_the_targets()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        rig.Game.FindCostMicros = 900;
        rig.Game.PositionCostMicros = 3;
        for (var i = 0; i < 50; i++) rig.Game.Add(LoopRig.Unknown, 500 + i, [LootLoop.OfferComponent]);
        rig.StepAfter(200);
        // nothing in reach: no target, no call in the targets' window (Find and the far positions are discovery's)
        Assert.Equal("", rig.Loop.CallsText());
    }
}

/// <summary>0.2.22, HadToRegister's Necropolis report (2026-12-02): with "Only what I can see" on, a target whose
/// line-of-sight check does not answer is left until one does (the height window, 0 = no limit by default, decided
/// before), and counted (sightUnknown=).</summary>
public sealed class SightUnknownCountTests
{
    [Fact]
    public void A_check_without_an_answer_leaves_the_target_until_one_answers()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        var twig = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1, y: -6);
        twig.Sight = Sight.Unknown;
        rig.ScanAfter(200);
        Assert.Equal(1, rig.Loop.Counters.SightUnknown);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == twig.Id);
        Assert.Contains("sightUnknown=1", rig.Loop.Counters.CountersLine());
        twig.Sight = Sight.Visible;
        rig.ScanAfter(LootLoop.SightCacheMs + 100);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
    }

    [Fact]
    public void Without_a_line_of_sight_check_the_height_window_still_decides()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        rig.Game.SightOn = false;
        var twig = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1, y: -6);
        twig.Sight = Sight.Unknown;
        rig.ScanAfter(200);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);   // 0 = no limit
    }
}
