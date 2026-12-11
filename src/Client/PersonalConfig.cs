// SPDX-License-Identifier: MIT
// The player's settings file as SettingsLink uses it: the values in use, one entry written at a time (all or
// nothing per entry, as Kiln's TrySet), and the last write failure. Kiln's ModConfig in the game; a fake in the offline
// tests, so a switch whose writes fail can be shown.
// A Kiln server may set some of these while the player is connected (Kiln's config sync: [Synced] entries, and since Kiln
// 0.2.0-dev.32.37 a server's locked settings, which reach client configs too): those entries run with the server's value
// (Value), are refused by TrySet, and the player's own value stays in the file (Own). Profiles keep the player's own.
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Client;

internal interface IPersonalConfig
{
    /// <summary>The values in use: the server's for the entries it sets now, the player's own for the rest.</summary>
    PersonalSettings Value { get; }

    /// <summary>The player's own values: <see cref="Value"/> with the file's value of every entry the server sets now
    /// (what profiles keep; it is back in use when the player leaves).</summary>
    PersonalSettings Own { get; }

    /// <summary>Whether the server sets this entry now (read-only while connected). Any thread.</summary>
    bool IsFromServer(string path);

    bool TrySet(string path, object? value, out string error);
    string? LastWriteError { get; }
}

internal sealed class KilnPersonalConfig(ModConfig<PersonalSettings> config) : IPersonalConfig
{
    public ModConfig<PersonalSettings> Config => config;
    public PersonalSettings Value => config.Value;

    public PersonalSettings Own
    {
        get
        {
            if (config.ServerValues.Count == 0) return config.Value;
            var own = config.Value.Clone();
            foreach (var e in config.Entries)
                if (e.FromServer)
                    try
                    {
                        SettingValues.Set(own, e.Path, e.FileValue);
                    }
                    catch (ArgumentException)
                    {
                        // an entry the settings class does not have as a property (none today): nothing to put back
                    }
            return own;
        }
    }

    public bool IsFromServer(string path) => config.IsFromServer(path);

    public bool TrySet(string path, object? value, out string error) => config.TrySet(path, value, out error);
    public string? LastWriteError => config.LastWriteError;
}
