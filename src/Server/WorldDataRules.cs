// SPDX-License-Identifier: MIT
// The stack-size and backpack rules as pure functions: no Kiln calls.
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace KilnAutoLoot.Server;

/// <summary>One item as the stack rule reads it: its id, the game's max stack and the max stack in effect now (another
/// mod's layer included; this mod's own layer is off when it is read).</summary>
internal readonly record struct StackItem(uint Id, int Original, int Current);

/// <summary>One item's raise: its id and the max stack this mod gives it.</summary>
internal readonly record struct StackRaise(uint Id, int Target);

internal static class WorldDataRules
{
    /// <summary>The 16-bit field's cap.</summary>
    public const int MaxStack = 65535;

    /// <summary>The items' max stack field, as kiln.content names it.</summary>
    public const string MaxStackField = "maxStackSize";

    /// <summary>Backpack_T3_NEW, the best backpack.</summary>
    public const string BestBackpack = "Backpack_T3_NEW";
    public static readonly Guid BestBackpackGuid = new("e43e65ad-24d6-4f1e-8c76-0270ef5ab0c6");

    /// <summary>Recipes whose debug name starts with this are backpack recipes.</summary>
    public const string BackpackRecipePrefix = "Special_Backpack_";

    /// <summary>An item's max stack for the wished size. 0 (or less) = the game's own; single items
    /// (1) stay 1; a wish below the game's own never lowers it; at most 65535.</summary>
    public static int StackTarget(int original, int wish)
    {
        if (wish <= 0 || original <= 1) return original;
        var target = Math.Min(wish, MaxStack);
        return target > original ? target : original;
    }

    /// <summary>Every item whose game max is above 1 and below the wish gets the wish (<see cref="StackTarget"/>); an item
    /// already at its target (another mod's layer) is left alone. In the items' order. The same items and values as
    /// 0.2.30's write per item.</summary>
    public static List<StackRaise> StackRaises(IEnumerable<StackItem> items, int wish)
    {
        var raises = new List<StackRaise>();
        if (wish <= 0) return raises;
        foreach (var item in items)
        {
            var target = StackTarget(item.Original, wish);
            if (target == item.Original || item.Current == target) continue;
            raises.Add(new StackRaise(item.Id, target));
        }
        return raises;
    }

    /// <summary>The raises as one kiln.content document (the data-pack format, for <c>Content.Apply</c>): each item by its
    /// id (<see cref="IdSelector"/>), its <c>maxStackSize</c> the target as a plain number.</summary>
    public static string StackDocument(IReadOnlyList<StackRaise> raises)
    {
        var buffer = new ArrayBufferWriter<byte>(64 + raises.Count * 40);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("format", 1);
            w.WriteStartObject("items");
            foreach (var r in raises)
            {
                w.WriteStartObject(IdSelector(r.Id));
                w.WriteNumber(MaxStackField, r.Target);
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>An item's selector in a kiln.content document: its id, <c>0x</c> and eight hex digits. It names exactly
    /// that entry, as a write per item did (a debug name could name another entry of the same name); for a mod built for
    /// the Gate it keeps the rule a Content code write, as the backpack recipes are.</summary>
    public static string IdSelector(uint id) => "0x" + id.ToString("x8", CultureInfo.InvariantCulture);

    public static bool IsBackpackRecipe(string debugName) =>
        debugName.StartsWith(BackpackRecipePrefix, StringComparison.Ordinal);

    /// <summary>Every input stack with a count above 1 needs 1 (category inputs keep their category).</summary>
    public static int BackpackInputCount(int count) => count > 1 ? 1 : count;
}
