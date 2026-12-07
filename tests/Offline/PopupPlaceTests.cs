// SPDX-License-Identifier: MIT
// Where the Skipped note shows (0.2.23, Core/PopupPlace): the default is Kiln's own place, the corners and offsets,
// the size, the stack, every box on the screen at every resolution and UI scale, and a dragged note's place.
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Offline;

public sealed class PopupPlaceTests
{
    private static readonly (float Width, float Height) Text = (200, 34);

    private static PopupBox[] Lay(PopupSettings place, float w, float h, float scale, params (float, float)[] texts)
    {
        var boxes = new PopupBox[texts.Length];
        var n = PopupLayout.Layout(place, w, h, scale, texts, boxes);
        return boxes[..n];
    }

    private static PopupSettings At(PopupCorner corner, float x = 0, float y = 0, int size = 100) =>
        new() { Corner = corner, OffsetX = x, OffsetY = y, Size = size };

    [Fact]
    public void Untouched_settings_keep_Kilns_own_note()
    {
        var s = new PopupSettings();
        Assert.Equal(PopupCorner.Default, s.Corner);
        Assert.Equal(0, s.OffsetX);
        Assert.Equal(0, s.OffsetY);
        Assert.Equal(100, s.Size);
        Assert.False(s.Own);   // the client shows Kiln's toast, as in 0.2.22
        Assert.Empty(Lay(s, 1920, 1080, 1, Text));
        // a size or an offset alone moves nothing: only a corner makes the note the mod's own
        Assert.False(new PopupSettings { Size = 180, OffsetX = 12, OffsetY = 30 }.Own);
    }

    [Theory]
    [InlineData(PopupCorner.TopLeft, 20, 20)]
    [InlineData(PopupCorner.TopRight, 1672, 20)]       // 1920 - 20 - (200 + 28)
    [InlineData(PopupCorner.BottomLeft, 20, 1014)]     // 1080 - 20 - (34 + 12)
    [InlineData(PopupCorner.BottomRight, 1672, 1014)]
    public void A_corner_puts_the_note_in_it_in_Kilns_size(PopupCorner corner, float x0, float y0)
    {
        var b = Assert.Single(Lay(At(corner), 1920, 1080, 1, Text));
        Assert.Equal(new PopupBox(x0, y0, x0 + 228, y0 + 46, 1), b);
    }

    [Theory]
    [InlineData(PopupCorner.TopLeft, 20 + 192, 20 + 54)]
    [InlineData(PopupCorner.TopRight, 1672 - 192, 20 + 54)]
    [InlineData(PopupCorner.BottomLeft, 20 + 192, 1014 - 54)]
    [InlineData(PopupCorner.BottomRight, 1672 - 192, 1014 - 54)]
    public void Offsets_move_it_away_from_its_corner_in_percent_of_the_screen(PopupCorner corner, float x0, float y0)
    {
        var b = Assert.Single(Lay(At(corner, x: 10, y: 5), 1920, 1080, 1, Text));
        Assert.Equal(x0, b.X0, 3);
        Assert.Equal(y0, b.Y0, 3);
        // the same place on a 4K screen: the same share of it
        var big = Assert.Single(Lay(At(corner, x: 10, y: 5), 3840, 2160, 2, (400, 68)));
        Assert.Equal(x0 * 2, big.X0, 3);
        Assert.Equal(y0 * 2, big.Y0, 3);
    }

    [Fact]
    public void The_UI_scale_scales_the_box_and_the_edge_room()
    {
        var b = Assert.Single(Lay(At(PopupCorner.TopLeft), 1920, 1080, 2, Text));
        Assert.Equal(new PopupBox(40, 40, 40 + 200 + 56, 40 + 34 + 24, 1), b);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(150)]
    [InlineData(200)]
    public void The_size_scales_text_bar_and_box(int size)
    {
        var k = size / 100f;
        var b = Assert.Single(Lay(At(PopupCorner.BottomRight, size: size), 1920, 1080, 1, Text));
        Assert.Equal(k, b.Scale, 4);
        Assert.Equal(228 * k, b.Width, 3);
        Assert.Equal(46 * k, b.Height, 3);
        Assert.Equal(1900, b.X1, 3);   // still against the corner's edges
        Assert.Equal(1060, b.Y1, 3);
    }

    [Fact]
    public void Notes_stack_away_from_their_corner_newest_at_the_corner()
    {
        var up = Lay(At(PopupCorner.BottomRight), 1920, 1080, 1, Text, (100, 34), Text);
        Assert.Equal(3, up.Length);
        Assert.Equal(1014, up[0].Y0);
        Assert.Equal(up[0].Y0 - 8, up[1].Y1, 3);
        Assert.Equal(up[1].Y0 - 8, up[2].Y1, 3);
        Assert.All(up, b => Assert.Equal(1900, b.X1, 3));   // each against the right edge, whatever its width

        var down = Lay(At(PopupCorner.TopLeft, size: 200), 1920, 1080, 1, Text, Text);
        Assert.Equal(down[0].Y1 + 16, down[1].Y0, 3);           // the gap grows with the size
        Assert.All(down, b => Assert.Equal(20, b.X0, 3));
    }

    [Fact]
    public void A_stack_with_no_room_left_shows_only_what_fits()
    {
        // 360 px high at 200 %: 92 px a note, 16 between: three fit under the top edge's room, the rest are not shown
        var texts = Enumerable.Repeat(Text, 6).ToArray();
        var shown = Lay(At(PopupCorner.TopLeft, size: 200), 640, 360, 1, texts);
        Assert.Equal(3, shown.Length);
        Assert.All(shown, b => Assert.InRange(b.Y1, 0, 360));
        // never more than MaxShown, however many there are
        Assert.Equal(PopupLayout.MaxShown, Lay(At(PopupCorner.BottomLeft, size: 50), 1920, 2160, 1, Enumerable.Repeat(Text, 10).ToArray()).Length);
    }

    [Fact]
    public void A_note_too_big_for_the_screen_shrinks_to_fit()
    {
        var b = Assert.Single(Lay(At(PopupCorner.TopRight, size: 200), 640, 360, 1, (900, 40)));
        Assert.Equal(0, b.X0, 3);
        Assert.Equal(640, b.X1, 3);
        Assert.True(b.Scale < 1);
        Assert.InRange(b.Y1, 0, 360);
    }

    [Fact]
    public void Every_note_stays_fully_on_screen_at_every_resolution_and_UI_scale()
    {
        (float W, float H)[] screens = [(1, 1), (320, 200), (640, 360), (800, 600), (853, 479), (1080, 1920), (1280, 720), (1366, 768), (1920, 1080), (2560, 1080), (3440, 1440), (3840, 2160), (7680, 4320)];
        float[] scales = [0.5f, 0.667f, 1, 1.25f, 1.5f, 2, 2.75f, 3];
        (float, float)[] texts = [(180, 34), (520, 34), (60, 17), (1400, 70)];
        foreach (var (w, h) in screens)
        foreach (var scale in scales)
        foreach (var corner in new[] { PopupCorner.TopLeft, PopupCorner.TopRight, PopupCorner.BottomLeft, PopupCorner.BottomRight })
        foreach (var off in new[] { 0f, 25f, 50f, 99f, -10f, float.NaN })
        foreach (var size in new[] { 0, 50, 100, 200, 500 })
        {
            var boxes = Lay(At(corner, off, off, size), w, h, scale, texts.Select(t => (t.Item1 * scale, t.Item2 * scale)).ToArray());
            Assert.NotEmpty(boxes);   // the newest always shows
            foreach (var b in boxes)
            {
                Assert.True(b.X0 >= 0 && b.Y0 >= 0 && b.X1 <= w + 0.01f && b.Y1 <= h + 0.01f,
                    $"{corner} {off} % {size} % at {w}x{h} x{scale}: {b}");
                Assert.True(b.Width > 0 && b.Height > 0);
            }
        }
    }

    [Fact]
    public void Values_from_a_hand_edited_file_are_kept_in_range()
    {
        var n = new PopupSettings { Corner = (PopupCorner)42, OffsetX = float.NaN, OffsetY = 75, Size = 10 }.Normalized();
        Assert.Equal(PopupCorner.Default, n.Corner);
        Assert.Equal(0, n.OffsetX);
        Assert.Equal(50, n.OffsetY);
        Assert.Equal(50, n.Size);
        Assert.Equal(200, new PopupSettings { Size = 999 }.Normalized().Size);
        Assert.Equal(0, new PopupSettings { OffsetX = -5, OffsetY = float.PositiveInfinity }.Normalized().OffsetX);
        Assert.Equal(0, new PopupSettings { OffsetY = float.PositiveInfinity }.Normalized().OffsetY);
    }

    [Fact]
    public void Reading_ownership_and_laying_out_notes_allocate_nothing_per_frame()
    {
        var place = At(PopupCorner.BottomRight, 12, 25, 150);
        var texts = new[] { Text, Text };
        var boxes = new PopupBox[texts.Length];
        for (var i = 0; i < 100; i++)
        {
            _ = place.Own;
            PopupLayout.Layout(place, 1920, 1080, 1, texts, boxes);
        }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1_000; i++)
        {
            _ = place.Own;
            PopupLayout.Layout(place, 1920, 1080, 1, texts, boxes);
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, bytes);
    }

    [Theory]
    [InlineData(1f, 16f)]
    [InlineData(1.25f, 20f)]
    [InlineData(2f, 32f)]
    [InlineData(0f, 16f)]
    [InlineData(-1f, 16f)]
    [InlineData(float.NaN, 16f)]
    [InlineData(float.PositiveInfinity, 16f)]
    public void The_note_s_text_is_the_classic_16_px_times_the_UI_scale(float scale, float pixels) =>
        Assert.Equal(pixels, PopupLayout.TextPixels(scale), 3);

    [Theory]
    [InlineData(1f, 50)]
    [InlineData(1.25f, 100)]
    [InlineData(2f, 200)]
    public void A_note_at_the_classic_text_size_is_dropped_back_where_it_was_laid_out(float scale, int size)
    {
        var px = PopupLayout.TextPixels(scale);
        var place = At(PopupCorner.BottomRight, 12, 7, size);
        var b = Assert.Single(Lay(place, 1920, 1080, scale, (0.5f * px * 14, px)));
        var back = PopupLayout.PlaceAt(b.X0, b.Y0, b.Width, b.Height, 1920, 1080, scale, size);
        Assert.Equal(place.Corner, back.Corner);
        Assert.Equal(12, back.OffsetX, 1);
        Assert.Equal(7, back.OffsetY, 1);
        Assert.Equal(size, back.Size);
    }

    [Fact]
    public void Reset_position_goes_back_to_Kilns_place_and_keeps_the_size()
    {
        var r = At(PopupCorner.BottomRight, 12, 30, 160).ResetPosition();
        Assert.True(r.SameAs(new PopupSettings { Size = 160 }));
        Assert.False(r.Own);
    }

    [Theory]
    [InlineData(1500, 900, PopupCorner.BottomRight)]
    [InlineData(100, 900, PopupCorner.BottomLeft)]
    [InlineData(1500, 100, PopupCorner.TopRight)]
    [InlineData(300, 200, PopupCorner.TopLeft)]
    [InlineData(860, 520, PopupCorner.BottomRight)]   // its middle (974, 543) is just past the screen's middle
    [InlineData(20, 20, PopupCorner.TopLeft)]         // right in the corner: no offsets
    public void A_dragged_note_is_saved_in_its_quarters_corner_and_lands_where_it_was_dropped(float x0, float y0, PopupCorner corner)
    {
        var place = PopupLayout.PlaceAt(x0, y0, 228, 46, 1920, 1080, 1, 100);
        Assert.Equal(corner, place.Corner);
        Assert.InRange(place.OffsetX, 0, PopupLayout.MaxOffset);
        Assert.InRange(place.OffsetY, 0, PopupLayout.MaxOffset);
        var b = Assert.Single(Lay(place, 1920, 1080, 1, Text));
        Assert.Equal(x0, b.X0, 0.25f);   // offsets are kept in 0.01 % steps: a quarter pixel at most here
        Assert.Equal(y0, b.Y0, 0.25f);
    }

    [Fact]
    public void A_note_dropped_past_an_edge_comes_back_on_screen_at_the_edge_room()
    {
        var place = PopupLayout.PlaceAt(1900, 1070, 228, 46, 1920, 1080, 1, 140);
        Assert.True(place.SameAs(At(PopupCorner.BottomRight, size: 140)));
        Assert.Equal((0f, 0f), PopupLayout.OnScreen(-50, float.NaN, 228, 46, 1920, 1080));
        Assert.Equal((1692f, 1034f), PopupLayout.OnScreen(5000, 5000, 228, 46, 1920, 1080));
    }
}
