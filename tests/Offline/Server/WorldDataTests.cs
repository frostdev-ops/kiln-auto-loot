// SPDX-License-Identifier: MIT
// The stack sizes as one kiln.content document (src/Server/WorldData.cs, WorldDataRules.cs): the same items and values
// as 0.2.30's write per item, one Content.Apply for all of them, and applied again after a change of the settings, a
// content application (pack reload) and a reload of the mod.
using System.Text.Json;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

/// <summary>kiln.content as WorldContentLayer sees it: a table of items with the game's max stack, another mod's layer and
/// this mod's layer. Only <see cref="Apply"/> writes stacks: <see cref="IWorldContent"/> has no write per item.</summary>
internal sealed class FakeWorldContent : IWorldContent
{
    internal sealed class Item
    {
        public uint Id;
        public int Original;
        public int? Other;   // another mod's layer
        public int? Mine;    // this mod's layer
        public int Effective => Mine ?? Other ?? Original;
    }

    public readonly List<Item> Table = [];
    public readonly List<(string Json, string Source)> Documents = [];
    public bool Available { get; set; } = true;
    public bool Ready { get; set; } = true;
    public bool StackGuard { get; private set; }   // as kiln.content: on once a max stack was raised, until the process ends
    public Action? Handler { get; private set; }
    // as kiln.content's apply_parsed_pack (packs.cpp): a refused field is an error and every other field of the document
    // still applies; an id the registry does not hold is a warning ("matches nothing")
    public uint? Refuse { get; set; }
    public uint? Missing { get; set; }
    public int Reverts, Backpacks, ItemReads, ReadPasses, LastApplied;

    public void OnReady(Action handler) => Handler = handler;

    /// <summary>kiln.content's ready callback: world load, a pack reload, the mod's packs applied again.</summary>
    public void FireReady() => Handler!();

    public void Revert()
    {
        Reverts++;
        foreach (var i in Table) i.Mine = null;
    }

    public IEnumerable<StackItem> Items()
    {
        ReadPasses++;
        foreach (var i in Table)
        {
            ItemReads++;
            yield return new StackItem(i.Id, i.Original, i.Effective);
        }
    }

    public ContentApplied Apply(string json, string source)
    {
        Documents.Add((json, source));
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("format").GetInt32());
        var applied = 0;
        var errors = new List<string>();
        var warnings = new List<string>();
        foreach (var p in doc.RootElement.GetProperty("items").EnumerateObject())
        {
            Assert.StartsWith("0x", p.Name, StringComparison.Ordinal);   // kiln.content reads "0x…" as the entry's id
            var id = Convert.ToUInt32(p.Name[2..], 16);
            if (id == Missing)
            {
                warnings.Add($"items {p.Name}: matches nothing");
                continue;
            }
            if (id == Refuse)
            {
                errors.Add($"items {p.Name}: maxStackSize: out of range");
                continue;
            }
            var item = Table.Single(i => i.Id == id);
            item.Mine = p.Value.GetProperty(WorldDataRules.MaxStackField).GetInt32();
            if (item.Mine > item.Original) StackGuard = true;
            applied++;
        }
        LastApplied = applied;
        return new ContentApplied(applied, errors, warnings);
    }

    public int ApplyBackpack()
    {
        Backpacks++;
        return 3;
    }

    public FakeWorldContent Copy()
    {
        var c = new FakeWorldContent();
        c.Table.AddRange(Table.Select(i => new Item { Id = i.Id, Original = i.Original, Other = i.Other, Mine = i.Mine }));
        return c;
    }

    public int[] Stacks() => Table.Select(i => i.Effective).ToArray();
}

public sealed class WorldDataTests
{
    private static readonly int[] Originals = [0, 1, 2, 5, 10, 20, 30, 50, 99, 100, 250, 500, 999, 1000, 9998, 9999, 10000, 20000, 65534, 65535];

    // each game size alone, under another mod's 9999, under another mod's double and under another mod's lowering
    private static FakeWorldContent Representative()
    {
        var c = new FakeWorldContent();
        uint id = 0x2b0c0000;
        foreach (var o in Originals)
            foreach (int? other in new int?[] { null, 9999, Math.Min(o * 2, 65535), 3 })
                c.Table.Add(new FakeWorldContent.Item { Id = id++, Original = o, Other = other });
        return c;
    }

    // 0.2.30's ApplyStacks, as it was, over the fake's table: one MaxStack write per item
    private static int PerItem(FakeWorldContent c, int maxStack)
    {
        var wish = Math.Clamp(maxStack, 0, WorldDataRules.MaxStack);
        if (wish <= 0) return 0;
        var raised = 0;
        foreach (var item in c.Table)
        {
            var original = item.Original;
            var target = WorldDataRules.StackTarget(original, wish);
            if (target == original || item.Effective == target) continue;
            item.Mine = target;
            raised++;
        }
        return raised;
    }

    private static (WorldContentLayer Layer, List<string> Info, List<string> Warn) Layer(FakeWorldContent c)
    {
        var info = new List<string>();
        var warn = new List<string>();
        return (new WorldContentLayer(c, info.Add, warn.Add), info, warn);
    }

    private static ServerSettings Settings(int maxStack, bool backpack = false) => new() { MaxStack = maxStack, BackpackCheat = backpack };

    private static int Entries(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("items").EnumerateObject().Count();
    }

    [Theory]
    [InlineData(9999)]
    [InlineData(500)]
    [InlineData(50)]
    [InlineData(30)]
    [InlineData(2)]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(65535)]
    [InlineData(70000)]
    public void Same_items_and_values_as_the_write_per_item(int maxStack)
    {
        var batch = Representative();
        var perItem = batch.Copy();
        var expected = PerItem(perItem, maxStack);
        var (layer, info, warn) = Layer(batch);

        layer.Apply(Settings(maxStack));
        batch.FireReady();

        Assert.Equal(perItem.Stacks(), batch.Stacks());
        Assert.Empty(warn);
        Assert.Contains(expected == 0 ? ": 0 items raised;" : $": {expected} items raised in one write (", Assert.Single(info));
        Assert.Equal(expected == 0 ? 0 : 1, batch.Documents.Count);
        if (expected > 0) Assert.Equal(expected, Entries(batch.Documents[0].Json));
        Assert.Equal(Math.Clamp(maxStack, 0, WorldDataRules.MaxStack), layer.AppliedStackSize);
    }

    [Fact]
    public void A_whole_registry_is_one_apply_and_one_read_pass()
    {
        // HTR's world: 2339 items raised of 4213
        var c = new FakeWorldContent();
        for (var i = 0; i < 4213; i++)
            c.Table.Add(new FakeWorldContent.Item { Id = 0x10000000u + (uint)i * 7, Original = i < 2339 ? 10 + i % 990 : i < 3800 ? 1 : 20000 });
        var perItem = c.Copy();
        Assert.Equal(2339, PerItem(perItem, 9999));
        var (layer, info, _) = Layer(c);

        layer.Apply(Settings(9999));
        Assert.Empty(c.Documents);   // content is applied from its ready callback, as before
        c.FireReady();

        var (json, source) = Assert.Single(c.Documents);
        Assert.Equal(WorldContentLayer.StackSource, source);
        Assert.Equal(2339, Entries(json));
        Assert.Equal(1, c.ReadPasses);
        Assert.Equal(4213, c.ItemReads);
        Assert.Equal(perItem.Stacks(), c.Stacks());
        Assert.True(c.StackGuard);
        Assert.Matches(@"^kiln-auto-loot: stack size 9999: 2339 items raised in one write \(\d+ ms\); best backpack off; stack guard on; applied in \d+ ms$",
            Assert.Single(info));
    }

    [Fact]
    public void A_settings_change_takes_the_layer_off_and_applies_the_new_one()
    {
        var c = Representative();
        var (layer, info, _) = Layer(c);
        layer.Apply(Settings(9999));
        c.FireReady();
        Assert.Equal((1, 1), (c.Reverts, c.Documents.Count));

        layer.Apply(Settings(500));
        var expected = Representative();
        PerItem(expected, 500);
        Assert.Equal((2, 2), (c.Reverts, c.Documents.Count));
        Assert.Equal(expected.Stacks(), c.Stacks());
        Assert.Equal(500, layer.AppliedStackSize);

        layer.Apply(Settings(500));   // the same settings again: nothing to do
        Assert.Equal((2, 2, 2), (c.Reverts, c.Documents.Count, info.Count));

        layer.Apply(Settings(500, backpack: true));
        Assert.Equal((3, 3, 1), (c.Reverts, c.Documents.Count, c.Backpacks));
        Assert.Equal(expected.Stacks(), c.Stacks());
        Assert.Contains("best backpack on (3 recipes)", info[^1]);

        layer.Apply(Settings(0));   // the game's own: the layer comes off, no document
        Assert.Equal((4, 3), (c.Reverts, c.Documents.Count));
        Assert.Equal(Representative().Stacks(), c.Stacks());
        Assert.Equal(0, layer.AppliedStackSize);
        Assert.StartsWith("kiln-auto-loot: stack size the game's own: 0 items raised; best backpack off", info[^1]);
    }

    [Fact]
    public void Content_applied_again_applies_the_same_document_again()
    {
        var c = Representative();
        var (layer, _, _) = Layer(c);
        layer.Apply(Settings(9999));
        c.FireReady();
        var first = c.Stacks();

        c.FireReady();   // a pack reload, or this mod's packs applied again after a reload

        Assert.Equal(2, c.Documents.Count);
        Assert.Equal(c.Documents[0], c.Documents[1]);
        Assert.Equal(2, c.Reverts);
        Assert.Equal(first, c.Stacks());
    }

    [Fact]
    public void A_reloaded_mod_applies_the_same_stacks()
    {
        var c = Representative();
        var (before, _, _) = Layer(c);
        before.Apply(Settings(9999));
        c.FireReady();
        var applied = c.Stacks();

        // the reload: Kiln takes the old instance's layer off; the new one starts with fresh state and hooks again
        c.Revert();
        Assert.Equal(Representative().Stacks(), c.Stacks());
        var (after, info, _) = Layer(c);
        after.Apply(Settings(9999));
        c.FireReady();

        Assert.Equal(applied, c.Stacks());
        Assert.Equal(c.Documents[0], c.Documents[^1]);
        Assert.Single(info);
    }

    [Fact]
    public void A_world_stop_takes_the_layer_off_and_the_next_world_applies_it_at_once()
    {
        var c = Representative();
        var (layer, _, _) = Layer(c);
        layer.Apply(Settings(9999));
        c.FireReady();
        var applied = c.Stacks();

        layer.Reset();
        Assert.Equal(Representative().Stacks(), c.Stacks());
        Assert.Equal(0, layer.AppliedStackSize);

        layer.Apply(Settings(9999));   // hooked already and content is ready
        Assert.Equal(applied, c.Stacks());
        Assert.Equal(2, c.Documents.Count);
    }

    [Fact]
    public void A_refused_document_takes_the_whole_layer_off()
    {
        var c = Representative();
        c.Refuse = 0x2b0c0038;   // game size 9998: raised, and in the middle of the document
        var (layer, info, warn) = Layer(c);
        layer.Apply(Settings(9999, backpack: true));
        c.FireReady();

        // kiln.content set every other item of the document; the mod took all of them off again, as a refused write did
        Assert.True(c.LastApplied > 0);
        Assert.Empty(info);
        Assert.Contains("items 0x2b0c0038: maxStackSize: out of range", Assert.Single(warn));
        Assert.Equal(2, c.Reverts);   // before and after
        Assert.Equal(0, c.Backpacks);
        Assert.Equal(0, layer.AppliedStackSize);
        Assert.Equal(Representative().Stacks(), c.Stacks());

        // the same settings again do not retry (as 0.2.30); a changed wish does, and with nothing refused it applies
        layer.Apply(Settings(9999, backpack: true));
        Assert.Single(c.Documents);
        c.Refuse = null;
        layer.Apply(Settings(500));
        var expected = Representative();
        PerItem(expected, 500);
        Assert.Equal(expected.Stacks(), c.Stacks());
        Assert.Equal(500, layer.AppliedStackSize);
    }

    [Fact]
    public void An_item_kiln_content_does_not_find_leaves_the_rest_raised_and_is_named()
    {
        var c = Representative();
        c.Missing = 0x2b0c0008;   // game size 2: raised
        var expected = Representative();
        var raised = PerItem(expected, 9999);
        expected.Table.Single(i => i.Id == 0x2b0c0008).Mine = null;
        var (layer, info, warn) = Layer(c);
        layer.Apply(Settings(9999));
        c.FireReady();

        Assert.Empty(warn);
        Assert.Contains($": {raised - 1} items raised in one write (", Assert.Single(info));
        Assert.Contains($"(kiln.content set {raised - 1} of {raised}: items 0x2b0c0008: matches nothing)", info[0]);
        Assert.Equal(expected.Stacks(), c.Stacks());
        Assert.Equal(9999, layer.AppliedStackSize);
    }

    [Fact]
    public void Without_kiln_content_nothing_is_read_or_written()
    {
        var c = Representative();
        c.Available = false;
        var (layer, info, warn) = Layer(c);
        layer.Apply(Settings(9999));

        Assert.Null(c.Handler);
        Assert.Equal((0, 0, 0), (c.ReadPasses, c.Documents.Count, c.Reverts));
        Assert.Empty(info);
        Assert.Contains("kiln.content is not available", Assert.Single(warn));
    }

    [Fact]
    public void The_document_names_each_item_by_its_id_in_order()
    {
        var json = WorldDataRules.StackDocument([new(0x2b0cf1d5, 9999), new(0x0000000a, 65535), new(0xffffffff, 2)]);

        Assert.Equal("""{"format":1,"items":{"0x2b0cf1d5":{"maxStackSize":9999},"0x0000000a":{"maxStackSize":65535},"0xffffffff":{"maxStackSize":2}}}""",
            json);
        Assert.Equal("""{"format":1,"items":{}}""", WorldDataRules.StackDocument([]));
    }

    [Fact]
    public void Raises_skip_single_items_bigger_items_and_items_at_their_target()
    {
        StackItem[] items = [new(1, 50, 50), new(2, 1, 1), new(3, 20000, 20000), new(4, 50, 9999), new(5, 50, 100), new(6, 0, 0)];

        Assert.Equal(new StackRaise[] { new(1, 9999), new(5, 9999) }, WorldDataRules.StackRaises(items, 9999));
        Assert.Empty(WorldDataRules.StackRaises(items, 0));
        Assert.Equal(new StackRaise[] { new(1, 65535), new(3, 65535), new(4, 65535), new(5, 65535) },
            WorldDataRules.StackRaises(items, 70000));
    }
}
