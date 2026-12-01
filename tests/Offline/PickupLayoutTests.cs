// SPDX-License-Identifier: MIT
// The pickup component per game build (0.2.18): Enshrouded's update of 2026-12-01 took itemId out of keen::ecs::PickupItem
// and Kiln refused 0.2.17, which had it compiled in. The shapes below are the two builds' reflection (Kiln's type dumps:
// server f0d824be / 26430253 and server d6037fd6 / 27054986, client 20f1d447 / 27063612).
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Offline;

public sealed class PickupLayoutTests
{
    private static readonly TypeShape OldPickupItem = new(PickupLayout.Classic, 28,
    [
        new("itemId", 0, 4, "keen::ItemId"), new("item", 4, 16, "keen::ItemReference"), new("level", 20, 4, "keen::uint32"),
        new("rarity", 24, 1, "keen::ItemRarity"), new("pickupAmount", 26, 2, "keen::uint16"),
    ]);

    private static readonly TypeShape NewPickupItem = new(PickupLayout.Classic, 20,
    [
        new("item", 0, 16, "keen::ItemReference"), new("level", 16, 1, "keen::uint8"), new("rarity", 17, 1, "keen::ItemRarity"),
        new("pickupAmount", 18, 2, "keen::uint16"),
    ]);

    private static readonly TypeShape PickupItemData = new("keen::ecs::PickupItemData", 8,
    [
        new("itemId", 0, 4, "keen::ItemId"), new("level", 4, 1, "keen::uint8"), new("rarity", 5, 1, "keen::ItemRarity"),
        new("pickupAmount", 6, 2, "keen::uint16"),
    ]);

    private static readonly TypeShape Dynamic = new(PickupLayout.Runtime, 8, [new("data", 0, 8, "keen::ecs::PickupItemData")]);

    private static Func<string, TypeShape?> Build(params TypeShape[] types) =>
        name => types.FirstOrDefault(t => t.QualifiedName == name);

    [Fact]
    public void The_old_build_reads_the_entity_s_PickupItem()
    {
        var l = PickupLayout.Resolve(Build(OldPickupItem), out _)!;
        Assert.Equal("PickupItem", l.Component);
        Assert.Equal((28, 0, 26, 2, 24, false), (l.Size, l.ItemAt, l.AmountAt, l.AmountSize, l.RarityAt, l.ItemFromTemplate));
        var bytes = new byte[28];
        BitConverter.GetBytes(4711u).CopyTo(bytes, 0);
        bytes[24] = 3;
        BitConverter.GetBytes((ushort)12).CopyTo(bytes, 26);
        Assert.True(l.TryRead(bytes, out var item, out var amount, out var rarity));
        Assert.Equal((4711u, 12, 3), (item, amount, rarity));
    }

    [Fact]
    public void The_updated_build_reads_DynamicRuntimePickupItem_s_data()
    {
        var l = PickupLayout.Resolve(Build(NewPickupItem, PickupItemData, Dynamic), out _)!;
        Assert.Equal("DynamicRuntimePickupItem", l.Component);
        Assert.Equal((8, 0, 6, 2, 5, true), (l.Size, l.ItemAt, l.AmountAt, l.AmountSize, l.RarityAt, l.ItemFromTemplate));
        byte[] bytes = [0x2a, 0x01, 0, 0, 7, 2, 5, 0];
        Assert.True(l.TryRead(bytes, out var item, out var amount, out var rarity));
        Assert.Equal((298u, 5, 2), (item, amount, rarity));
    }

    [Fact]
    public void The_updated_build_s_PickupItem_without_an_itemId_is_never_used()
    {
        Assert.Null(PickupLayout.Resolve(Build(NewPickupItem), out var why));
        Assert.Contains("DynamicRuntimePickupItem", why);
        Assert.Null(PickupLayout.Resolve(Build(), out _));
    }

    [Fact]
    public void A_shape_whose_fields_do_not_fit_is_refused()
    {
        var shifted = PickupItemData with { Fields = [new("itemId", 6, 4, "keen::ItemId"), new("pickupAmount", 4, 2, "keen::uint16")] };
        Assert.Null(PickupLayout.Resolve(Build(shifted, Dynamic), out _));
        var wide = OldPickupItem with { Fields = [new("itemId", 0, 8, "keen::uint64"), new("pickupAmount", 26, 2, "keen::uint16")] };
        Assert.Null(PickupLayout.Resolve(Build(wide), out _));
    }

    [Fact]
    public void Bytes_shorter_than_the_layout_read_nothing()
    {
        var l = PickupLayout.Resolve(Build(PickupItemData, Dynamic), out _)!;
        Assert.False(l.TryRead(new byte[5], out var item, out _, out var rarity));
        Assert.Equal((0u, -1), (item, rarity));
    }
}
