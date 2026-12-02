// SPDX-License-Identifier: MIT
// What the mod reads from the player's own game data (Server/GameData reads it, the JSON cache keeps it), as plain
// records: no Kiln types, so the classifiers in src/Core are fed and tested without the game.
namespace KilnAutoLoot.Core;

/// <summary>One entity template of the game.</summary>
/// <param name="Components">The short type names of its components ("Destructible", "PickupItem", "RuntimePickupItem",
/// ...).</param>
/// <param name="Values">The few field values the rules read, by "Component.field" ("MiningNode.resourceType" = "Wood",
/// "AreaLootOverride.exclude" = "true"). Text as the game's reflection gives it; enums by name.</param>
/// <param name="Drops">Templates this one drops as pickups (its pickup drop references).</param>
/// <param name="Yield">Item ids it gives: its pickup item and the items of its default inventory.</param>
/// <param name="YieldMax">Per item of its default inventory, the most that inventory can give (the countMax of every
/// stack naming the item, added up), before the world's Loot Amount scales it; null = none known.</param>
public sealed record TemplateFacts(Guid Guid, string Name, string Family, IReadOnlyList<string> Components,
    IReadOnlyDictionary<string, string> Values, IReadOnlyList<Guid> Drops, IReadOnlyList<uint> Yield,
    IReadOnlyDictionary<uint, int>? YieldMax = null)
{
    private HashSet<string>? _set;

    public bool Has(string component) => (_set ??= new HashSet<string>(Components, StringComparer.Ordinal)).Contains(component);

    public string? Value(string key) => Values.TryGetValue(key, out var v) ? v : null;

    public bool IsTrue(string key) => string.Equals(Value(key), "True", StringComparison.OrdinalIgnoreCase);

    /// <summary>The template component that makes a template a pickup, per game build. Up to Enshrouded's update of
    /// 2026-12-01 it is PickupItem (its item by reference, PickupItem.item, or by id, PickupItem.itemId.value); since then
    /// the game data has RuntimePickupItem in its place (its item by id, RuntimePickupItem.data.itemId.value): on client
    /// 27063612 no template has a PickupItem left, the loose logs and stones, the generic drops, the fish, the
    /// collectibles and the bait swarms alike. 0.2.18 looked for PickupItem only, and on the updated game took only the
    /// drops that carried their own item (Nyssara, 0.2.18).</summary>
    public static readonly string[] PickupComponents = ["PickupItem", "RuntimePickupItem"];

    /// <summary>The template's pickup component (<see cref="PickupComponents"/>), null when it has none.</summary>
    public string? PickupComponent()
    {
        foreach (var c in PickupComponents)
            if (Has(c)) return c;
        return null;
    }

    /// <summary>The template is a pickup: it has PickupItem or RuntimePickupItem (<see cref="PickupComponents"/>).</summary>
    public bool HasPickup() => PickupComponent() is not null;

    /// <summary>The item the template's pickup names, 0 = none known: PickupItem's reference (resolved through
    /// <paramref name="byGuid"/>) or its id, else RuntimePickupItem's id; only an id <paramref name="ids"/> has counts (the
    /// data often says 0, the generic drops always: the game sets their item at the spawn).</summary>
    public uint PickupItemId(IReadOnlyDictionary<Guid, uint> byGuid, IReadOnlySet<uint> ids)
    {
        if (Value("PickupItem.item") is { } r && Guid.TryParse(r, out var g) && byGuid.TryGetValue(g, out var byRef)) return byRef;
        foreach (var key in PickupIdKeys)
            if (Value(key) is { } v && uint.TryParse(v, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var id) && id != 0 && ids.Contains(id))
                return id;
        return 0;
    }

    private static readonly string[] PickupIdKeys = ["PickupItem.itemId.value", "RuntimePickupItem.data.itemId.value"];
}

/// <summary>One item of the game.</summary>
/// <param name="Category">The game's item category, as the game spells it ("Materials", "Consumables", ...).</param>
/// <param name="English">The English display name, "" when none is known.</param>
/// <param name="German">The German display name, "" when none is known.</param>
/// <param name="Templates">Every template GUID the item's data refers to (what it places, drops or shows).</param>
/// <param name="Values">The few field values the rules read ("isQuestItem", ...), as the reflection gives them.</param>
public sealed record ItemFacts(uint Id, string Name, Guid Guid, string Category, int MaxStack, string English, string German,
    IReadOnlyList<Guid> Templates, IReadOnlyDictionary<string, string> Values)
{
    public string? Value(string key) => Values.TryGetValue(key, out var v) ? v : null;
}

/// <summary>Everything read from one game's data.</summary>
public sealed record GameFacts(IReadOnlyList<TemplateFacts> Templates, IReadOnlyList<ItemFacts> Items);
