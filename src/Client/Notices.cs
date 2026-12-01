// SPDX-License-Identifier: MIT
// The notices: two lines with the mod's name in front, shown for 3 s (the one-time smash notices 8 s). Kiln draws them with Hud.Toast (its own place
// and look: bottom right, stacked, the newest at the bottom). A toast with the same text as one still on screen is
// not added again. Pure: the caller shows it.
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;

namespace KilnAutoLoot.Client;

internal static class NoticeText
{
    public const string ModName = "Kiln Auto Loot";
    public const long ToastMs = 3000;

    /// <summary>The toast text for a server notice, or null when there is nothing to show (an item without a name in
    /// items.txt).</summary>
    public static string? For(NoticeKind kind, string? itemName, string menuKey, bool german, Func<string, bool, string> get) => kind switch
    {
        NoticeKind.InventoryFull => Compose(get("fullLine1", german), get("fullLine2", german)),
        NoticeKind.LeftBehind when !string.IsNullOrEmpty(itemName) =>
            Compose(string.Format(get("leftBehindLine1", german), itemName), string.Format(get("leftBehindLine2", german), menuKey)),
        _ => null,
    };

    /// <summary>How long a one-time smash notice stays: longer than the others, it comes only once ever.</summary>
    public const long OnceToastMs = 8000;

    /// <summary>The toast text for a one-time smash notice (0.2.17). BuildablesOff names the way to the switch with the
    /// window's own labels: "&lt;menu key&gt; &gt; Smashing &gt; Also buildable furniture".</summary>
    public static string ForSmash(SmashNotice notice, string menuKey, bool german) => notice switch
    {
        SmashNotice.BuildablesOff => Compose(Texts.Get("buildablesLeftLine1", german),
            string.Format(Texts.Get("buildablesLeftLine2", german), menuKey, Texts.Section("smashing", german),
                Texts.Label("smashBuildables", german))),
        _ => Compose(Texts.Get("playerBuiltLine1", german), Texts.Get("playerBuiltLine2", german)),
    };

    public static string Compose(string line1, string? line2 = null) =>
        string.IsNullOrEmpty(line2) ? $"{ModName}  {line1}" : $"{ModName}  {line1}\n{line2}";
}

/// <summary>Keeps the same text off the screen twice at once.</summary>
internal sealed class ToastBook(IClock clock)
{
    private readonly Dictionary<string, long> _shown = new();

    public bool ShouldShow(string text)
    {
        lock (_shown)
        {
            var now = clock.NowMs;
            if (_shown.TryGetValue(text, out var at) && now - at < NoticeText.ToastMs) return false;
            if (_shown.Count > 64)
                foreach (var old in _shown.Where(p => now - p.Value >= NoticeText.ToastMs).Select(p => p.Key).ToList()) _shown.Remove(old);
            _shown[text] = now;
            return true;
        }
    }
}

internal sealed class WallClock : IClock
{
    public long NowMs => Environment.TickCount64;
}
