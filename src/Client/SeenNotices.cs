// SPDX-License-Identifier: MIT
// The one-time smash notices the player's game has shown (0.2.17): seen-notices.json in the mod's data folder, beside
// profiles.json. Its own file, not a setting: a profile switch would put a profile's old value back, and the server has
// no use for it. Written at once (a temporary file, then moved over the old one). A file that does not read counts as
// nothing seen; a write that fails still keeps the notice off for the rest of the session. No Kiln calls; any thread.
using System.Text.Json;
using KilnAutoLoot.Net;

namespace KilnAutoLoot.Client;

internal sealed class SeenNotices(string directory)
{
    public const string FileName = "seen-notices.json";

    private readonly object _lock = new();
    private HashSet<string>? _seen;

    public string FilePath => Path.Combine(directory, FileName);

    /// <summary>True the first time ever for <paramref name="notice"/> (show it now); it is written down at once.</summary>
    public bool TakeFirst(SmashNotice notice)
    {
        var name = notice.ToString();
        lock (_lock)
        {
            _seen ??= Load();
            if (!_seen.Add(name)) return false;
            Save(_seen);
            return true;
        }
    }

    private HashSet<string> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new(StringComparer.Ordinal);
            var names = JsonSerializer.Deserialize<string[]>(File.ReadAllText(FilePath));
            return new(names ?? [], StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(StringComparer.Ordinal);
        }
    }

    private void Save(HashSet<string> seen)
    {
        var tmp = FilePath + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(tmp, JsonSerializer.Serialize(seen.Order(StringComparer.Ordinal).ToArray()));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // not written: shown again in a later session at most
        }
    }
}
