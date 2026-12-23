// SPDX-License-Identifier: MIT
// SettingsLink's profile switch, delete and reset against a settings file whose writes fail, and the refusal of settings
// too large for one message. The file is a fake (IPersonalConfig); profiles.json goes to a temporary folder.
using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Client;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Offline.LootServerTests;
using KilnAutoLoot.Server;
using Xunit;
using Texts = KilnAutoLoot.Core.Texts;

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
    private readonly FakeClock _clock = new() { NowMs = 10_000 };
    private readonly FakePersonalConfig _file = new();
    private readonly SettingsLink _link;
    private readonly List<string> _switched = [];

    public SettingsLinkTests()
    {
        _link = new SettingsLink(new KilnAutoLoot.Server.LootServer(new Data()), _clock);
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

    // ------------------------------------------------------------------- point 2: retry unanswered remote settings reply

    private static ServerInfoMsg Reply() =>
        new(SettingsJson.Write(new PersonalSettings()), SettingsJson.WriteLimits(new ServerLimits()), 9999, false, false, true, true, 0);

    [Fact]
    public void Remote_settings_ask_again_every_few_seconds_until_the_server_replies()
    {
        var sent = new List<PersonalMsg>();
        var warns = new List<string>();
        _link.RemoteReady = () => true;
        _link.SendRemote = m => { sent.Add(m); return true; };
        _link.LogWarn = warns.Add;

        _link.SendIfChanged();
        Assert.Single(sent);

        _clock.NowMs += SettingsLink.ReplyRetryIntervalMs - 1;
        _link.TickRemoteReply();
        Assert.Single(sent);

        _clock.NowMs += 1;
        _link.TickRemoteReply();
        Assert.Equal(2, sent.Count);

        _link.SetInfo(Reply());
        _clock.NowMs += SettingsLink.ReplyRetryIntervalMs * 5;
        _link.TickRemoteReply();
        Assert.Equal(2, sent.Count);
        Assert.Empty(warns);
    }

    [Fact]
    public void Remote_settings_stop_retrying_and_log_once_when_the_server_never_replies()
    {
        var sent = new List<PersonalMsg>();
        var warns = new List<string>();
        _link.RemoteReady = () => true;
        _link.SendRemote = m => { sent.Add(m); return true; };
        _link.LogWarn = warns.Add;

        _link.SendIfChanged();
        Assert.Single(sent);

        for (var i = 0; i < SettingsLink.ReplyMaxAttempts + 5; i++)
        {
            _clock.NowMs += SettingsLink.ReplyRetryIntervalMs;
            _link.TickRemoteReply();
        }
        Assert.Equal(SettingsLink.ReplyMaxAttempts, sent.Count);
        Assert.Single(warns);

        // Changing a setting later starts a fresh retry cycle and stops once answered.
        Assert.True(_link.CommitNow(new PersonalSettings { Radius = 25 }));
        Assert.Equal(SettingsLink.ReplyMaxAttempts + 1, sent.Count);
        _clock.NowMs += SettingsLink.ReplyRetryIntervalMs;
        _link.TickRemoteReply();
        Assert.Equal(SettingsLink.ReplyMaxAttempts + 2, sent.Count);
        _link.SetInfo(Reply());
        _clock.NowMs += SettingsLink.ReplyRetryIntervalMs;
        _link.TickRemoteReply();
        Assert.Equal(SettingsLink.ReplyMaxAttempts + 2, sent.Count);
        Assert.Single(warns);
    }

    [Fact]
    public void Remote_settings_do_not_retry_without_the_channel_or_after_disconnect()
    {
        var sent = 0;
        var warns = new List<string>();
        var ready = false;
        _link.RemoteReady = () => ready;
        _link.SendRemote = _ => { sent++; return true; };
        _link.LogWarn = warns.Add;

        _link.SendIfChanged();
        _clock.NowMs += SettingsLink.ReplyRetryIntervalMs * 2;
        _link.TickRemoteReply();
        Assert.Equal(0, sent);
        Assert.Empty(warns);

        ready = true;
        _link.SendIfChanged();
        Assert.Equal(1, sent);
        ready = false;
        _link.Forget();
        _clock.NowMs += SettingsLink.ReplyRetryIntervalMs * 20;
        _link.TickRemoteReply();
        Assert.Equal(1, sent);
        Assert.Empty(warns);
    }

    // ------------------------------------------------------------------- point 14c: debounce F9 toggle settings writes

    [Fact]
    public void Toggle_key_does_not_write_each_press_and_writes_once_after_the_last_press()
    {
        var sent = new List<PersonalMsg>();
        _link.RemoteReady = () => true;
        _link.SendRemote = m => { sent.Add(m); return true; };

        var s1 = _link.ToggleLootingNow();
        Assert.NotNull(s1);
        Assert.False(s1!.Looting);
        Assert.False(_link.Personal.Looting);
        Assert.Equal(0, _file.Writes);
        Assert.Single(sent);
        Assert.False(SettingsJson.Read(sent[^1].Json)!.Looting);

        _clock.NowMs += 500;
        var s2 = _link.ToggleLootingNow();
        Assert.True(s2!.Looting);
        Assert.Equal(0, _file.Writes);
        Assert.Equal(2, sent.Count);
        Assert.True(SettingsJson.Read(sent[^1].Json)!.Looting);

        _clock.NowMs += 500;
        var s3 = _link.ToggleLootingNow();
        Assert.False(s3!.Looting);
        Assert.False(_link.Personal.Looting);
        Assert.Equal(0, _file.Writes);
        Assert.Equal(3, sent.Count);

        _clock.NowMs += SettingsLink.ToggleSaveDelayMs - 1;
        Assert.False(_link.FlushPendingToggle(force: false));
        Assert.Equal(0, _file.Writes);

        _clock.NowMs += 1;
        Assert.True(_link.FlushPendingToggle(force: false));
        Assert.Equal(1, _file.Writes);
        Assert.False(_file.Own.Looting);
        Assert.False(Saved.SettingsOf(Book.Active.Id)!.Looting);
    }

    [Fact]
    public void Toggle_key_pressed_back_to_saved_value_writes_nothing()
    {
        Assert.False(_link.ToggleLootingNow()!.Looting);
        _clock.NowMs += 400;
        Assert.True(_link.ToggleLootingNow()!.Looting);
        Assert.Equal(0, _file.Writes);

        _clock.NowMs += SettingsLink.ToggleSaveDelayMs;
        Assert.False(_link.FlushPendingToggle(force: false));
        Assert.Equal(0, _file.Writes);
        Assert.True(_file.Own.Looting);
    }

    [Fact]
    public void Toggle_key_pending_write_flushes_when_stopping()
    {
        Assert.False(_link.ToggleLootingNow()!.Looting);
        Assert.Equal(0, _file.Writes);
        Assert.False(_link.Personal.Looting);

        _link.Stop();
        Assert.Equal(1, _file.Writes);
        Assert.False(_file.Own.Looting);
        Assert.False(Saved.SettingsOf(Book.Active.Id)!.Looting);
    }

    [Fact]
    public void Toggle_key_pending_write_flushes_before_profile_switch_and_yields_to_window_commit()
    {
        Assert.False(_link.ToggleLootingNow()!.Looting);
        Assert.Equal(0, _file.Writes);
        Assert.True(_link.SwitchNow(BuiltInProfiles.Wood));
        Assert.False(Book.SettingsOf(BuiltInProfiles.Everything)!.Looting);
        Assert.True(_file.Own.Looting);   // Wood profile has Looting = true

        var writesBefore = _file.Writes;
        Assert.False(_link.ToggleLootingNow()!.Looting);
        Assert.Equal(writesBefore, _file.Writes);
        var edited = _link.Personal.Clone();
        edited.Radius = 25;
        Assert.True(_link.CommitNow(edited));
        var writesAfterCommit = _file.Writes;
        Assert.True(writesAfterCommit > writesBefore);
        _clock.NowMs += SettingsLink.ToggleSaveDelayMs + 1000;
        Assert.False(_link.FlushPendingToggle(force: false));
        Assert.Equal(writesAfterCommit, _file.Writes);
    }

    [Fact]
    public void External_config_change_to_another_setting_keeps_pending_toggle_while_looting_change_or_lock_clears_it()
    {
        var evCtor = typeof(ConfigChangedEvent).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance,
            [typeof(ConfigFile), typeof(IReadOnlyList<string>), typeof(IReadOnlyList<string>), typeof(ConfigChangeSource)])!;
        var onChanged = typeof(SettingsLink).GetMethod("OnFileChanged", BindingFlags.NonPublic | BindingFlags.Instance)!;
        ConfigChangedEvent Changed(ConfigChangeSource source, params string[] paths) =>
            (ConfigChangedEvent)evCtor.Invoke([null!, paths, Array.Empty<string>(), source]);

        // Pending F9 toggle (true -> false on disk still true); editing a different setting must not wipe it.
        Assert.False(_link.ToggleLootingNow()!.Looting);
        Assert.Equal(0, _file.Writes);
        onChanged.Invoke(_link, [Changed(ConfigChangeSource.File, "radius")]);
        Assert.False(_link.Personal.Looting);
        Assert.True(_link.FlushPendingToggle(force: true));
        Assert.False(_file.Own.Looting);

        // Editing looting directly in the file clears the pending toggle so the file wins.
        Assert.True(_link.ToggleLootingNow()!.Looting);
        onChanged.Invoke(_link, [Changed(ConfigChangeSource.File, "looting")]);
        Assert.False(_link.Personal.Looting);
        Assert.False(_link.FlushPendingToggle(force: true));

        // Locking looting from the server clears the pending toggle so leaving the server does not resurrect it.
        Assert.True(_link.ToggleLootingNow()!.Looting);
        _file.Server["looting"] = false;
        onChanged.Invoke(_link, [Changed(ConfigChangeSource.Server, "looting")]);
        _file.Server.Clear();
        Assert.False(_link.Personal.Looting);
        Assert.False(_link.FlushPendingToggle(force: true));
    }

    [Fact]
    public void Stop_flushes_pending_toggle_without_sending_remote_settings_or_arming_retries()
    {
        var ready = false;
        var sent = 0;
        _link.RemoteReady = () => ready;
        _link.SendRemote = _ => { sent++; return true; };

        Assert.False(_link.ToggleLootingNow()!.Looting);
        Assert.Equal(0, _file.Writes);
        Assert.Equal(0, sent);

        ready = true;
        _link.Stop();
        Assert.Equal(1, _file.Writes);
        Assert.False(_file.Own.Looting);
        Assert.Equal(0, sent);
        _clock.NowMs += SettingsLink.ReplyRetryIntervalMs;
        Assert.False(_link.RetryDue());
    }

    [Fact]
    public void SendInfo_does_not_warn_for_a_player_without_the_mod()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var data = new Data();
            var server = new LootServer(data);
            var cfg = Config.Register<ServerSettings>(ConfigKind.Server, "sendinfo-vanilla-" + Guid.NewGuid().ToString("N")[..8]);
            var loop = new LootLoop(new FakeGame(), _clock, data, (_, _) => { }, _ => { });
            const BindingFlags priv = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(LootServer).GetField("_config", priv)!.SetValue(server, cfg);
            typeof(LootServer).GetField("_loop", priv)!.SetValue(server, loop);
            var player = new EntityId(77);
            loop.Join(player);

            typeof(LootServer).GetMethod("SendInfo", priv)!.Invoke(server, [player]);

            var warned = (HashSet<EntityId>)typeof(LootServer).GetField("_sendInfoWarned", priv)!.GetValue(server)!;
            Assert.Empty(warned);
            Assert.Empty(kiln.FindLogs("could not send settings reply"));
        });
    }
}
