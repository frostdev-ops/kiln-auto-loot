// SPDX-License-Identifier: MIT
// Where a live ground pickup keeps its item, read per game build from the game's own reflection (kiln.types), so the mod
// compiles in no field of one build. Kiln refuses to load a mod whose compiled Kiln.Game fields the running build lacks:
// 0.2.17 read Ecs.PickupItem.itemId, which Enshrouded's update of 2026-12-01 took away, and no longer loaded there.
//   - up to server 26430253 / client 26430625: the entity's keen::ecs::PickupItem (28 bytes) { itemId u32 +0, item +4,
//     level +20, rarity +24, pickupAmount u16 +26 };
//   - since server 27054986 / clients 27054636 and 27063612: keen::ecs::DynamicRuntimePickupItem (8 bytes)
//     { data: PickupItemData { itemId u32 +0, level u8 +4, rarity +5, pickupAmount u16 +6 } }. PickupItem (20 bytes,
//     no itemId) is template data there and no entity has it. A pickup the world placed carries item id 0: the game
//     gives its template's item (the template's RuntimePickupItem), as Kiln's own pickup readers note.
// Pure: the shapes come in through a lookup, so the rules are tested without the game.
namespace KilnAutoLoot.Core;

/// <summary>A struct type as the game's reflection gives it: its qualified name, size and fields (base classes first).</summary>
public sealed record TypeShape(string QualifiedName, int Size, IReadOnlyList<FieldShape> Fields);

/// <summary>A field: its name, offset in the struct, its type's size and qualified name.</summary>
public sealed record FieldShape(string Name, int Offset, int Size, string TypeName);

/// <summary>The build's pickup component and where its item id, amount and rarity sit.</summary>
/// <param name="Component">The component's short name (World.Find, World.ReadBytes).</param>
/// <param name="ItemFromTemplate">True where a pickup with item id 0 takes its template's item (the newer builds).</param>
public sealed record PickupLayout(string Component, int Size, int ItemAt, int AmountAt, int AmountSize, int RarityAt,
    bool ItemFromTemplate)
{
    public const string Runtime = "keen::ecs::DynamicRuntimePickupItem";
    public const string Classic = "keen::ecs::PickupItem";

    /// <summary>The first of the two shapes the build has: DynamicRuntimePickupItem { PickupItemData data }, then
    /// PickupItem with its own itemId. Null (with <paramref name="why"/>) when it has neither.</summary>
    public static PickupLayout? Resolve(Func<string, TypeShape?> find, out string why)
    {
        why = "";
        if (find(Runtime) is { } runtime && Field(runtime, "data") is { } data && find(data.TypeName) is { } inner &&
            Item(inner, data.Offset, runtime, ShortName(Runtime), fromTemplate: true) is { } dynamic)
            return dynamic;
        if (find(Classic) is { } classic && Item(classic, 0, classic, ShortName(Classic), fromTemplate: false) is { } own)
            return own;
        why = "the game's reflection has neither keen::ecs::DynamicRuntimePickupItem { PickupItemData data } nor " +
              "keen::ecs::PickupItem with an itemId";
        return null;
    }

    /// <summary>Item id, amount and rarity (-1 = not known) from the component's bytes; false when they are too short.</summary>
    public bool TryRead(ReadOnlySpan<byte> bytes, out uint item, out int amount, out int rarity)
    {
        item = 0;
        amount = 0;
        rarity = -1;
        if (bytes.Length < ItemAt + 4 || bytes.Length < AmountAt + AmountSize || (RarityAt >= 0 && bytes.Length <= RarityAt))
            return false;
        item = BitConverter.ToUInt32(bytes.Slice(ItemAt, 4));
        amount = AmountSize == 2 ? BitConverter.ToUInt16(bytes.Slice(AmountAt, 2)) : (int)Math.Min(int.MaxValue, BitConverter.ToUInt32(bytes.Slice(AmountAt, 4)));
        if (RarityAt >= 0) rarity = bytes[RarityAt];
        return true;
    }

    public override string ToString() =>
        $"{Component} ({Size} bytes: itemId +{ItemAt}, pickupAmount +{AmountAt}, rarity {(RarityAt >= 0 ? $"+{RarityAt}" : "none")}" +
        $"{(ItemFromTemplate ? "; item id 0 = its template's item" : "")})";

    private static PickupLayout? Item(TypeShape st, int baseAt, TypeShape component, string name, bool fromTemplate)
    {
        if (Field(st, "itemId") is not { Size: 4 } id || Field(st, "pickupAmount") is not { Size: 2 or 4 } amount) return null;
        var rarity = Field(st, "rarity") is { Size: 1 } r ? baseAt + r.Offset : -1;
        var layout = new PickupLayout(name, component.Size, baseAt + id.Offset, baseAt + amount.Offset, amount.Size, rarity, fromTemplate);
        return layout.ItemAt + 4 <= layout.Size && layout.AmountAt + layout.AmountSize <= layout.Size && layout.RarityAt < layout.Size &&
               layout.ItemAt >= 0 && layout.AmountAt >= 0
            ? layout
            : null;
    }

    private static FieldShape? Field(TypeShape st, string name)
    {
        foreach (var f in st.Fields)
            if (f.Name == name) return f;
        return null;
    }

    private static string ShortName(string qualified) => qualified[(qualified.LastIndexOf(':') + 1)..];
}
