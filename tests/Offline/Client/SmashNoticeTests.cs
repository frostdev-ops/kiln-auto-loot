// SPDX-License-Identifier: MIT
// 0.2.17: the one-time smash notices (asked by HadToRegister). The server sends them as a LeftBehind notice whose item id
// is a marker no game item has, so a game with 0.2.16 or older decodes it as before and shows nothing (no unknown
// notice kind, no decode error); 0.2.17 shows each one once ever (seen-notices.json in the mod's data folder).
using Kiln;
using KilnAutoLoot.Client;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using Xunit;

namespace KilnAutoLoot.Offline.Client;

public sealed class SmashNoticeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kal-seen-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static NoticeMsg RoundTrip(NoticeMsg m)
    {
        var w = new NetWriter();
        m.Encode(w);
        var r = new NetReader(w.ToArray());
        var back = NoticeMsg.Decode(ref r);
        Assert.True(r.End);
        return back;
    }

    [Theory]
    [InlineData(SmashNotice.BuildablesOff)]
    [InlineData(SmashNotice.PlayerBuilt)]
    public void A_smash_notice_rides_on_LeftBehind_and_round_trips(SmashNotice n)
    {
        var back = RoundTrip(NoticeMsg.ForSmash(n));
        Assert.Equal(NoticeKind.LeftBehind, back.Kind);   // a kind every older game decodes
        Assert.Equal(n, NoticeMsg.SmashNoticeOf(back));
    }

    [Fact]
    public void A_skip_list_notice_is_no_smash_notice()
    {
        Assert.Null(NoticeMsg.SmashNoticeOf(new NoticeMsg(NoticeKind.LeftBehind, 3087876)));
        Assert.Null(NoticeMsg.SmashNoticeOf(new NoticeMsg(NoticeKind.InventoryFull, NoticeMsg.ForSmash(SmashNotice.PlayerBuilt).ItemId)));
    }

    [Fact]
    public void An_older_game_shows_nothing_for_a_smash_notice()
    {
        // 0.2.16's client: LeftBehind looks the item up (no game item has the marker id) and shows nothing without a name
        var m = RoundTrip(NoticeMsg.ForSmash(SmashNotice.BuildablesOff));
        var items = ItemTable.Parse(new StringReader("3087876\tWood_Twig\tTwigs\tZweige\t1\tMaterial\t\t\t20\n"));
        string? name = items.TryGet(m.ItemId, out var row) ? ItemTable.DisplayOf(row, false) : null;
        Assert.Null(name);
        Assert.Null(NoticeText.For(m.Kind, name, "F8", false, KilnAutoLoot.Core.Texts.Get));
        // the marker ids sit above every item id of the game's data (4,274 items, highest 4294860398 = 0xFFFE5E6E)
        Assert.True(NoticeMsg.ForSmash(SmashNotice.BuildablesOff).ItemId > 0xFFFE5E6Eu);
        Assert.True(NoticeMsg.ForSmash(SmashNotice.PlayerBuilt).ItemId > 0xFFFE5E6Eu);
    }

    [Fact]
    public void The_switch_notice_names_the_way_to_the_switch_in_both_languages()
    {
        var en = NoticeText.ForSmash(SmashNotice.BuildablesOff, "F8", false);
        Assert.Contains("Some furniture here was left alone", en);
        Assert.Contains("F8 > Smashing > Also buildable furniture", en);
        var de = NoticeText.ForSmash(SmashNotice.BuildablesOff, "F8", true);
        Assert.Contains("F8 > Zertrümmern > Auch baubare Möbel", de);
        Assert.StartsWith(NoticeText.ModName, en);
    }

    [Fact]
    public void The_player_built_notice_says_it_is_never_smashed()
    {
        var en = NoticeText.ForSmash(SmashNotice.PlayerBuilt, "F8", false);
        Assert.Contains("never", en);
        Assert.DoesNotContain("F8", en);   // nothing to switch: a player's piece always stays
        Assert.NotEqual(en, NoticeText.ForSmash(SmashNotice.PlayerBuilt, "F8", true));
    }

    [Fact]
    public void Each_notice_shows_once_ever_also_after_a_restart()
    {
        var seen = new SeenNotices(_dir);
        Assert.True(seen.TakeFirst(SmashNotice.PlayerBuilt));
        Assert.False(seen.TakeFirst(SmashNotice.PlayerBuilt));
        Assert.True(seen.TakeFirst(SmashNotice.BuildablesOff));   // the other one is its own
        var later = new SeenNotices(_dir);                         // the game started again
        Assert.False(later.TakeFirst(SmashNotice.PlayerBuilt));
        Assert.False(later.TakeFirst(SmashNotice.BuildablesOff));
    }

    [Fact]
    public void A_broken_seen_file_counts_as_nothing_seen_and_is_written_anew()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, SeenNotices.FileName), "{ not json");
        var seen = new SeenNotices(_dir);
        Assert.True(seen.TakeFirst(SmashNotice.PlayerBuilt));
        Assert.False(new SeenNotices(_dir).TakeFirst(SmashNotice.PlayerBuilt));
    }

    [Fact]
    public void A_folder_that_cannot_be_written_still_shows_the_notice_only_once_this_session()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "not-a-folder");
        File.WriteAllText(file, "");
        var seen = new SeenNotices(file);   // a file where the folder should be: every write fails
        Assert.True(seen.TakeFirst(SmashNotice.PlayerBuilt));
        Assert.False(seen.TakeFirst(SmashNotice.PlayerBuilt));
    }
}
