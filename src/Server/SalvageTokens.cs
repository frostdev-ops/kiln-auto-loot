// SPDX-License-Identifier: MIT
// The Salvage tab's row tokens. A row's token is what the client sends back in a command (SalvageCmdMsg): the server
// gives it for one particular item (entity and stamp) and reads it back to that very item, so a player's salvage takes
// the item they saw, never one that got its id since. The low 32 bits are the item entity (marks and Keep go by it, as
// in 0.2.20, whose tokens were only that); the high 32 bits are a number this server gave, never 0. A token this server
// did not give for an item it showed (a bare entity id from an older server's window, a forged or stale one) reads as
// no item: nothing is salvaged by it. Clients only send tokens back, so a 0.2.20 client works as before. Tick thread.
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

internal sealed class SalvageTokens
{
    /// <summary>Tokens kept at most; past it they start over (tokens of older windows then read as no item).</summary>
    public const int Max = 1 << 16;

    private readonly Dictionary<ItemKey, ulong> _tokens = new();
    private readonly Dictionary<ulong, ItemKey> _items = new();
    private uint _given;

    /// <summary>The token of this item, the same one each time. An item without a stamp gets its bare entity id: it can
    /// be marked and kept, never salvaged from the window.</summary>
    public ulong Of(ItemKey item)
    {
        if (item.Stamp == 0 || item.Entity.IsNone) return item.Entity.Value;
        if (_tokens.TryGetValue(item, out var t)) return t;
        if (_tokens.Count >= Max) Clear();
        do
        {
            if (++_given == 0) _given = 1;
            t = ((ulong)_given << 32) | item.Entity.Value;
        } while (_items.ContainsKey(t));
        _tokens[item] = t;
        _items[t] = item;
        return t;
    }

    /// <summary>The very item this server gave <paramref name="token"/> for; null for any other token.</summary>
    public ItemKey? Item(ulong token) => _items.TryGetValue(token, out var k) ? k : null;

    public void Clear()
    {
        _tokens.Clear();
        _items.Clear();
    }
}
