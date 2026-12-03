// SPDX-License-Identifier: MIT
// The Skipped note's place and size in the player's own file (0.2.23, Client/SkippedPopup): untouched it is Kiln's own
// toast, a saved place reads back the same, a hand-edited file is kept in range.
using System.Text.Json;
using Kiln.TestKit;
using KilnAutoLoot.Client;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Offline;

public sealed class SkippedPopupTests
{
    private static SkippedPopup NewPopup() => new(() => false, work =>
    {
        work();
        return true;
    }, () => "");

    private static JsonElement ReadFile(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        return doc.RootElement.Clone();
    }

    [Fact]
    public void The_place_round_trips_through_the_players_own_file()
    {
        var place = new PopupSettings { Corner = PopupCorner.BottomRight, OffsetX = 12.5f, OffsetY = 3.25f, Size = 150 };
        string saved;
        using (var kiln = new KilnHarness())
            saved = kiln.Run(() =>
            {
                var popup = NewPopup();
                popup.Start();
                try
                {
                    // no file yet: the defaults, Kiln's own toast as in 0.2.22
                    Assert.True(popup.Saved.SameAs(new PopupSettings()));
                    Assert.False(popup.Own);
                    Assert.Null(popup.SaveError);

                    Assert.True(popup.SaveNow(place));
                    Assert.Null(popup.SaveError);
                    Assert.True(popup.Own);
                    Assert.True(popup.Saved.SameAs(place));
                    var path = Path.Combine(kiln.ConfigDirectory, "popup-client.json");
                    var file = ReadFile(path);
                    Assert.Equal(12.5, file.GetProperty("offsetX").GetDouble(), 3);
                    Assert.Equal(3.25, file.GetProperty("offsetY").GetDouble(), 3);
                    Assert.Equal(150, file.GetProperty("size").GetInt32());
                    Assert.Equal("bottomRight", file.GetProperty("corner").GetString(), ignoreCase: true);
                    return File.ReadAllText(path);
                }
                finally { popup.Stop(); }
            });

        // the next start of the game reads it back
        using (var kiln = new KilnHarness())
            kiln.Run(() =>
            {
                Directory.CreateDirectory(kiln.ConfigDirectory);
                File.WriteAllText(Path.Combine(kiln.ConfigDirectory, "popup-client.json"), saved);
                var again = NewPopup();
                again.Start();
                try
                {
                    Assert.True(again.Saved.SameAs(place));
                    Assert.True(again.Own);
                    // Reset position: Kiln's place again, the size kept for the next corner
                    Assert.True(again.SaveNow(again.Saved.ResetPosition()));
                    Assert.False(again.Own);
                    Assert.True(again.Saved.SameAs(new PopupSettings { Size = 150 }));
                }
                finally { again.Stop(); }
            });
    }

    [Fact]
    public void A_hand_edited_file_is_kept_in_range()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            Directory.CreateDirectory(kiln.ConfigDirectory);
            File.WriteAllText(Path.Combine(kiln.ConfigDirectory, "popup-client.json"),
                """{ "corner": "topLeft", "offsetX": 80, "offsetY": -4, "size": 900 }""");
            var popup = NewPopup();
            popup.Start();
            try
            {
                var s = popup.Saved;
                Assert.InRange(s.OffsetX, 0, PopupLayout.MaxOffset);
                Assert.InRange(s.OffsetY, 0, PopupLayout.MaxOffset);
                Assert.InRange(s.Size, PopupLayout.MinSize, PopupLayout.MaxSize);
                Assert.True(Enum.IsDefined(s.Corner));
            }
            finally { popup.Stop(); }
        });
    }

    [Fact]
    public void An_older_queued_save_cannot_replace_a_newer_local_edit()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var pending = new Queue<Action>();
            var popup = new SkippedPopup(() => true, a => { pending.Enqueue(a); return true; }, () => "sample");
            popup.Start();
            try
            {
                popup.Commit(new PopupSettings { Corner = PopupCorner.TopLeft });
                popup.Commit(new PopupSettings { Corner = PopupCorner.TopLeft, Size = 150 });
                pending.Dequeue()();
                Assert.Equal(150, popup.Current.Size);
                var next = popup.Current.Clone();
                next.OffsetX = 10;
                popup.Commit(next);
                while (pending.TryDequeue(out var save)) save();
                Assert.Equal(150, popup.Saved.Size);
                Assert.Equal(10, popup.Saved.OffsetX);
            }
            finally { popup.Stop(); }
        });
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"not an object\"")]
    [InlineData("{ not json")]
    [InlineData("""{ "corner": {}, "offsetX": [], "offsetY": null, "size": "huge" }""")]
    [InlineData("""{ "corner": 999999999999999999999, "offsetX": 1e10000, "offsetY": -1e10000, "size": 1e10000 }""")]
    public void A_hostile_settings_file_does_not_throw(string json)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            Directory.CreateDirectory(kiln.ConfigDirectory);
            File.WriteAllText(Path.Combine(kiln.ConfigDirectory, "popup-client.json"), json);
            var popup = NewPopup();
            try
            {
                popup.Start();
                Assert.True(Enum.IsDefined(popup.Saved.Corner));
                Assert.InRange(popup.Saved.OffsetX, 0, PopupLayout.MaxOffset);
                Assert.InRange(popup.Saved.OffsetY, 0, PopupLayout.MaxOffset);
                Assert.InRange(popup.Saved.Size, PopupLayout.MinSize, PopupLayout.MaxSize);
            }
            finally { popup.Stop(); }
        });
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(200, 255)]
    [InlineData(1500, 255)]
    [InlineData(2750, 127)]
    [InlineData(3000, 0)]
    public void The_note_fades_in_and_out_as_Kilns_toast(long ageMs, byte alpha) => Assert.Equal(alpha, SkippedPopup.Fade(ageMs));
}
