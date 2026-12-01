// SPDX-License-Identifier: MIT
// A crop or plant the skip list leaves gets one log line naming the item (HadToRegister, 0.2.15: his planted berry
// bushes stayed, and nothing in the log said it was the skip list, nor whether it still was after he edited it).
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class SkipLeftLineTests
{
    private static List<string> Lines(LoopRig rig) => rig.CounterLines.Where(l => l.Contains("on your skip list")).ToList();

    private static readonly ServerSettings CounterLogOn = new() { CounterLog = true };

    [Fact]
    public void A_crop_left_by_the_skip_list_is_logged_once_naming_the_item()
    {
        var rig = new LoopRig(s => s.SkipList = "=Plant Fiber", server: CounterLogOn);
        var crop = rig.Game.Add(LoopRig.Crop, 2, LoopRig.OfferInv);
        crop.Offer = new Offer(true, false, 9);
        rig.Game.Add(LoopRig.Crop, 3, LoopRig.OfferInv).Offer = new Offer(true, false, 10);   // a second bed of the same crop
        rig.ScanFor(3000);
        var line = Assert.Single(Lines(rig));
        Assert.Contains("T1_Plant_Growth_Test_2_harvest", line);
        Assert.Contains("Plant Fiber", line);
        Assert.Empty(rig.Game.Loots);
        Assert.DoesNotContain(rig.KeyLines, l => l.Contains("on your skip list"));   // the counter log only, not kiln.log
    }

    [Fact]
    public void A_plant_left_by_the_skip_list_is_logged_again_after_the_list_changes()
    {
        var rig = new LoopRig(s => s.SkipList = "=Plant Fiber", server: CounterLogOn);
        rig.Game.Add(LoopRig.Bush, 2, LoopRig.OfferInv).Offer = new Offer(true, false, 9);
        rig.ScanFor(3000);
        Assert.Single(Lines(rig));
        // the player edits the list and the bush's item is still on it: said again, so a log shows it after the change
        rig.Loop.SetPersonal(rig.Player, new PersonalSettings { SkipList = "=Plant Fiber, =Apple" });
        rig.ScanFor(3000);
        Assert.Equal(2, Lines(rig).Count);
        // off the list: harvested, nothing more said
        rig.Loop.SetPersonal(rig.Player, new PersonalSettings { SkipList = "=Apple", OpenDelay = 0 });
        rig.ScanFor(3000);
        Assert.Equal(2, Lines(rig).Count);
    }

    [Fact]
    public void Without_the_counter_log_nothing_is_written()
    {
        var rig = new LoopRig(s => s.SkipList = "=Plant Fiber");
        rig.Game.Add(LoopRig.Crop, 2, LoopRig.OfferInv).Offer = new Offer(true, false, 9);
        rig.ScanFor(3000);
        Assert.DoesNotContain(rig.KeyLines, l => l.Contains("on your skip list"));
        Assert.Empty(rig.CounterLines);
        Assert.Empty(rig.Game.Loots);
    }

    [Fact]
    public void The_lines_stop_at_the_cap_for_the_world_however_often_the_settings_change()
    {
        var rig = new LoopRig(s => s.SkipList = "=Plant Fiber", server: CounterLogOn);
        rig.Game.Add(LoopRig.Bush, 2, LoopRig.OfferInv).Offer = new Offer(true, false, 9);
        for (var i = 0; i < LootLoop.MaxSkipLeftLines + 50; i++)
        {
            // every change re-arms the bush's line (the radius differs, so each is a new setting)
            rig.Loop.SetPersonal(rig.Player, new PersonalSettings { SkipList = "=Plant Fiber", Radius = 10 + i % 2 });
            rig.ScanFor(200);
        }
        Assert.Equal(LootLoop.MaxSkipLeftLines, Lines(rig).Count);
        Assert.Single(rig.CounterLines, l => l.Contains("lines in this world; the rest are left out"));
        Assert.Equal(LootLoop.MaxSkipLeftLines + 1, rig.CounterLines.Count);
        Assert.Empty(rig.Game.Loots);
    }

    [Fact]
    public void Ground_pickups_and_corpses_keep_their_own_notes()
    {
        var rig = new LoopRig(s => s.SkipList = "=Twigs", server: CounterLogOn);
        rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        rig.ScanFor(3000);
        Assert.Empty(Lines(rig));
    }
}

public sealed class SettingsLineTextTests
{
    [Fact]
    public void The_settings_line_carries_the_whole_skip_list()
    {
        // HadToRegister's lists were cut at 80 characters, so a log could not show what else was on them
        var list = string.Join(", ", Enumerable.Range(1, 30).Select(i => $"=Some_Long_Item_Name_{i:00}"));
        Assert.Equal(list, LootServer.SkipText(list));
        Assert.Equal("", LootServer.SkipText(null));
        // a quote in an entry cannot end the quoted list early
        Assert.Equal("=Odd\\\"Name", LootServer.SkipText("=Odd\"Name"));
    }

    [Fact]
    public void A_very_long_skip_list_is_cut_after_whole_entries_with_the_count_left_out()
    {
        // a list at the message bounds (256 entries of 96 characters) would make a 25 KB line per settings message
        var list = string.Join(", ", Enumerable.Range(1, 256).Select(i => "=" + new string('x', 90) + i.ToString("000")));
        var text = LootServer.SkipText(list);
        Assert.True(text.Length <= 4100, $"{text.Length} characters");
        Assert.StartsWith("=" + new string('x', 90) + "001, ", text);
        var shown = text[..text.IndexOf(" ... and ", StringComparison.Ordinal)].Split(", ").Length;
        Assert.EndsWith($" ... and {256 - shown} more", text);
    }

    [Fact]
    public void A_line_break_in_the_skip_list_cannot_start_a_new_log_line()
    {
        Assert.Equal("=Apple  [12:00:00] fake", LootServer.SkipText("=Apple\r\n[12:00:00] fake"));
    }
}
