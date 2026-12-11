// SPDX-License-Identifier: MIT
// SettingsLink's profile switch, delete and reset against a settings file whose writes fail, and the refusal of settings
// too large for one message. The file is a fake (IPersonalConfig); profiles.json goes to a temporary folder.
using KilnAutoLoot.Client;
using KilnAutoLoot.Core;
using Xunit;

namespace KilnAutoLoot.Offline.Client;

/// <summary>A settings file in memory. Fail: every write fails; FailPath: writes to that entry fail. Server: entries a
/// Kiln server sets while connected (path -> its value): they run with the server's value, TrySet refuses them, and the
/// player's own stays (Own), as Kiln's ModConfig does.</summary>
internal sealed class FakePersonalConfig : IPersonalConfig
{
    private PersonalSettings _own = new();
    public readonly Dictionary<string, object?> Server = new(StringComparer.OrdinalIgnoreCase);
    public bool Fail;
    public string? FailPath;
    public int Writes;
    public string? LastWriteError { get; private set; }

    public PersonalSettings Own => _own;

    public PersonalSettings Value
    {
        get
        {
            if (Server.Count == 0) return _own;
            var v = _own.Clone();
            foreach (var (path, value) in Server) SettingValues.Set(v, path, value);
            return v;
        }
    }

    public bool IsFromServer(string path) => Server.ContainsKey(path);

    public bool TrySet(string path, object? value, out string error)
    {
        if (Server.ContainsKey(path))
        {
            error = $"{path} is the server's value while you are connected";
            return false;
        }
        if (Fail || path == FailPath)
        {
            error = LastWriteError = "cannot write kiln-auto-loot-client.json: read-only";
            return false;
        }
        var next = _own.Clone();
        SettingValues.Set(next, path, value);
        _own = next;
        Writes++;
        error = "";
        LastWriteError = null;
        return true;
    }
}

public class SettingsLinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kal-link-" + Guid.NewGuid().ToString("N"));
    private readonly FakePersonalConfig _file = new();
    private readonly SettingsLink _link = new(new KilnAutoLoot.Server.LootServer(new Data()));
    private readonly List<string> _switched = [];

    public SettingsLinkTests()
    {
        _link.Attach(_file, _dir, "Mine");
        _link.ProfileSwitched += p => _switched.Add(p.Id);
    }

    public void Dispose()
    {
        _link.FlushProfiles();   // no write lands after the folder is gone
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private ProfileBook Book => _link.Profiles!;

    private ProfileBook Saved
    {
        get
        {
            Assert.True(_link.FlushProfiles());   // the profiles are written by a background writer (0.2.22)
            return ProfileBook.FromJson(File.ReadAllText(Path.Combine(_dir, ProfileStore.FileName)))!;
        }
    }

    [Fact]
    public void A_switch_puts_the_profile_in_use_and_says_so()
    {
        Assert.True(_link.SwitchNow(BuiltInProfiles.Wood));
        Assert.Equal(BuiltInProfiles.Wood, Book.Active.Id);
        Assert.Equal(FilterMode.Only, _file.Value.ItemFilter);
        Assert.Equal(BuiltInProfiles.Settings(BuiltInProfiles.Wood).OnlyList, _file.Value.OnlyList);
        Assert.Equal([BuiltInProfiles.Wood], _switched);
        Assert.Equal(BuiltInProfiles.Wood, Saved.Active.Id);
        Assert.Null(_link.SwitchError);
    }

    [Fact]
    public void A_switch_whose_writes_fail_changes_no_profile_and_says_why()
    {
        _file.Fail = true;
        Assert.False(_link.SwitchNow(BuiltInProfiles.Wood));
        Assert.Equal(BuiltInProfiles.Everything, Book.Active.Id);
        Assert.Equal(BuiltInProfiles.Settings(BuiltInProfiles.Wood).OnlyList, Book.SettingsOf(BuiltInProfiles.Wood)!.OnlyList);
        Assert.Equal(FilterMode.Only, Saved.SettingsOf(BuiltInProfiles.Wood)!.ItemFilter);   // the file kept Wood too
        Assert.Equal(BuiltInProfiles.Everything, Saved.Active.Id);
        Assert.Empty(_switched);
        Assert.Equal("profileWriteFailed", _link.SwitchError?.TextKey);
        Assert.Contains("read-only", _link.SwitchError?.Detail);
    }

    [Fact]
    public void A_switch_that_fails_half_way_puts_the_previous_settings_back()
    {
        _file.FailPath = "onlyList";   // itemFilter is written before it
        Assert.False(_link.SwitchNow(BuiltInProfiles.Wood));
        Assert.Equal(FilterMode.Skip, _file.Value.ItemFilter);                          // written back
        Assert.Empty(SettingValues.Changed(new PersonalSettings(), _file.Value));
        Assert.Empty(SettingValues.Changed(new PersonalSettings(), Book.SettingsOf(BuiltInProfiles.Everything)!));
        Assert.Equal(FilterMode.Only, Book.SettingsOf(BuiltInProfiles.Wood)!.ItemFilter);
        Assert.Equal(BuiltInProfiles.Everything, Book.Active.Id);
        Assert.Empty(_switched);
    }

    // HadToRegister 2026-12-02 (0.2.20, hosted): F9 held one server step 129 ms; the profile file's write and rename on
    // the tick thread were part of it, on a disk where small writes took seconds. The change is done (the settings file,
    // the server told) before the profile file is written.
    [Fact]
    public void A_change_does_not_wait_for_the_profile_file()
    {
        using var disk = new ManualResetEventSlim(false);
        Assert.True(_link.FlushProfiles());
        _link.Store!.BeforeWrite = () => disk.Wait(10_000);   // a disk that takes its time
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(_link.CommitNow(new PersonalSettings { Looting = false }));
        Assert.True(clock.ElapsedMilliseconds < 1_000, $"{clock.ElapsedMilliseconds} ms");
        Assert.False(_file.Value.Looting);                    // the settings file has it
        Assert.False(_link.FlushProfiles(50));                // the profile write is still on its way
        disk.Set();
        Assert.False(Saved.SettingsOf(Book.Active.Id)!.Looting);   // and lands
        Assert.Null(_link.ProfileError);
    }

    [Fact]
    public void Changes_made_while_a_profile_write_waits_end_in_the_file_with_the_last()
    {
        using var disk = new ManualResetEventSlim(false);
        Assert.True(_link.FlushProfiles());
        _link.Store!.BeforeWrite = () => disk.Wait(10_000);
        Assert.True(_link.CommitNow(new PersonalSettings { Radius = 20 }));
        Assert.True(_link.CommitNow(new PersonalSettings { Radius = 21 }));
        Assert.True(_link.CommitNow(new PersonalSettings { Radius = 22, Looting = false }));
        disk.Set();
        var saved = Saved.SettingsOf(Book.Active.Id)!;
        Assert.Equal((22f, false), (saved.Radius, saved.Looting));
    }

    [Fact]
    public void A_profile_with_a_value_out_of_range_is_not_switched_to_and_nothing_is_written()
    {
        var json = Book.ToJson().Replace("\"radius\": 15", "\"radius\": 999");
        Assert.True(_link.FlushProfiles());   // the seeded book's write is not still on its way
        File.WriteAllText(Path.Combine(_dir, ProfileStore.FileName), json);
        var file = new FakePersonalConfig();
        var link = new SettingsLink(new KilnAutoLoot.Server.LootServer(new Data()));
        link.Attach(file, _dir, "Mine");
        Assert.Equal(999f, link.Profiles!.SettingsOf(BuiltInProfiles.Plunder)!.Radius);
        Assert.False(link.SwitchNow(BuiltInProfiles.Plunder));
        Assert.Equal(0, file.Writes);
        Assert.Equal("profileOutOfRange", link.SwitchError?.TextKey);
        Assert.Equal(999f, link.Profiles.SettingsOf(BuiltInProfiles.Plunder)!.Radius);   // kept for the player to fix
        Assert.Equal(BuiltInProfiles.Everything, link.Profiles.Active.Id);
        Assert.True(link.FlushProfiles());
    }

    [Fact]
    public void Deleting_the_active_profile_when_the_switch_fails_deletes_nothing()
    {
        Assert.True(_link.SwitchNow(BuiltInProfiles.Stone));
        _file.Fail = true;
        Assert.False(_link.DeleteNow(BuiltInProfiles.Stone));
        Assert.Equal(BuiltInProfiles.Ids, Book.Snapshot.Profiles.Select(p => p.Id));
        Assert.Equal(BuiltInProfiles.Stone, Book.Active.Id);
        _file.Fail = false;
        Assert.True(_link.DeleteNow(BuiltInProfiles.Stone));
        Assert.Equal(BuiltInProfiles.Everything, Book.Active.Id);
        Assert.DoesNotContain(BuiltInProfiles.Stone, Saved.Snapshot.Profiles.Select(p => p.Id));
    }

    [Fact]
    public void Resetting_the_active_built_in_when_the_writes_fail_resets_nothing()
    {
        Assert.True(_link.SwitchNow(BuiltInProfiles.Treasure));
        var edited = _file.Value.Clone();
        edited.Radius = 7;
        Assert.True(_link.CommitNow(edited));
        Assert.Equal(7f, Book.SettingsOf(BuiltInProfiles.Treasure)!.Radius);   // the change went into the active profile
        _file.Fail = true;
        Assert.False(_link.ResetNow(BuiltInProfiles.Treasure));
        Assert.Equal(7f, Book.SettingsOf(BuiltInProfiles.Treasure)!.Radius);
        _file.Fail = false;
        Assert.True(_link.ResetNow(BuiltInProfiles.Treasure));
        Assert.Equal(15f, _file.Value.Radius);
        Assert.Equal(15f, Book.SettingsOf(BuiltInProfiles.Treasure)!.Radius);
    }

    [Fact]
    public void Settings_too_large_for_one_message_are_refused_and_the_window_is_told()
    {
        string List(char c) => string.Join(", ", Enumerable.Range(0, SkipListBounds.MaxEntries)
            .Select(i => "=" + new string(c, SkipListBounds.MaxEntryLength - 8) + i.ToString("D4")));
        // German letters are written escaped (\u00e4, six bytes each), so lists that are each within their bounds can
        // still add up past one message
        var huge = new PersonalSettings { SkipList = List('ä'), OnlyList = List('ö'), CarryLimits = List('ü') };
        Assert.True(SettingsRules.ListsWithin(huge));           // each list alone is within its bounds
        Assert.False(SettingsRules.FitsMessage(huge));
        var reloads = 0;
        _link.PersonalChanged += () => reloads++;
        Assert.False(_link.CommitNow(huge));
        Assert.True(_link.TooLarge);
        Assert.Equal(0, _file.Writes);
        Assert.Equal(1, reloads);                                // the window takes the saved settings again
        Assert.True(_link.CommitNow(new PersonalSettings { Radius = 20 }));
        Assert.False(_link.TooLarge);
        Assert.Equal(20f, _file.Value.Radius);
    }

    // ------------------------------------------------------------------- a Kiln server that sets settings (Kiln 0.2.0-dev.32.37)

    [Fact]
    public void The_servers_values_never_reach_a_profile()
    {
        Assert.True(_link.CommitNow(new PersonalSettings { Radius = 22 }));
        _file.Server["radius"] = 40f;          // the server locks the radius while connected
        _file.Server["looting"] = false;
        Assert.Equal(40f, _link.Personal.Radius);
        // a change of another setting copies the settings into the active profile: the player's own radius, not 40
        var edit = _link.Personal.Clone();
        edit.OpenDelay = 1.5f;
        Assert.True(_link.CommitNow(edit));
        Assert.Null(_link.SaveError);           // the window's copy holds the server's values: they are not changes
        var saved = Saved.SettingsOf(Book.Active.Id)!;
        Assert.Equal((22f, true, 1.5f), (saved.Radius, saved.Looting, saved.OpenDelay));
        // leaving: the player's own values are in use again and the profile already holds them
        _file.Server.Clear();
        Assert.Equal(22f, _link.Personal.Radius);
    }

    [Fact]
    public void A_switch_that_would_change_a_setting_the_server_holds_waits_and_changes_nothing()
    {
        _file.Server["itemFilter"] = FilterMode.Skip;   // Wood changes the filter to Only
        Assert.False(_link.SwitchNow(BuiltInProfiles.Wood));
        Assert.Equal("profileServerHeld", _link.SwitchError?.TextKey);
        Assert.Equal("itemFilter", _link.SwitchError?.Detail);
        Assert.Equal(BuiltInProfiles.Everything, Book.Active.Id);
        Assert.Equal(0, _file.Writes);
        Assert.Empty(_switched);
        Assert.Contains(Texts.Label("itemFilter", false), Texts.Format("profileServerHeld", false, Texts.Label("itemFilter", false)));

        // a setting the profiles agree on may be held: the switch goes through and the profile keeps the player's own
        _file.Server.Clear();
        _file.Server["radius"] = 40f;
        Assert.True(_link.SwitchNow(BuiltInProfiles.Wood));
        Assert.Equal(BuiltInProfiles.Wood, Book.Active.Id);
        Assert.Equal(40f, _file.Value.Radius);
        Assert.Equal(BuiltInProfiles.Settings(BuiltInProfiles.Wood).Radius, Saved.SettingsOf(BuiltInProfiles.Wood)!.Radius);
    }
}
