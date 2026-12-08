// SPDX-License-Identifier: MIT
// Where the Skipped note shows (0.2.23, HadToRegister's ask). The default is Kiln's own place: the note is a Hud.Toast,
// exactly as before. A corner the player picks: the mod draws the note itself, in that corner, moved from it by two
// offsets (percent of the screen, so it sits in the same spot at every resolution), in a size of 50-200 %. The player
// can also drag a sample note there (Move on screen): the corner of the quarter it is dropped in, and its distance
// from that corner. Every note stays fully on the screen. Pure: the client draws what Layout returns.
// Saved in the player's own game (kiln-auto-loot-popup-client.json in Kiln's active config folder: the launcher
// profile's config/ folder, or kiln/config/ without a profile), never sent to a server and not part of an Auto Loot
// profile, like the window's language.
using Kiln;

namespace KilnAutoLoot.Core;

/// <summary>Where the Skipped note sits: Kiln's own place (the default), or a corner of the screen.</summary>
public enum PopupCorner { Default, TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>The Skipped note's place and size (the player's game only). Property names are the file's keys.</summary>
public sealed class PopupSettings
{
    [Comment("Where the Skipped note shows: default (where Kiln shows its notes, as before), topLeft, topRight, bottomLeft or bottomRight.")]
    public PopupCorner Corner { get; set; } = PopupCorner.Default;
    [Comment("How far the note sits from its corner's left or right edge, in percent of the screen's width (0-50)."), Range(0, 50)]
    public float OffsetX { get; set; }
    [Comment("How far the note sits from its corner's top or bottom edge, in percent of the screen's height (0-50)."), Range(0, 50)]
    public float OffsetY { get; set; }
    [Comment("The note's size in percent: its text, bar and box (50-200). Used with a corner; Kiln's own place keeps Kiln's size."), Range(50, 200)]
    public int Size { get; set; } = PopupLayout.DefaultSize;

    /// <summary>The mod draws the note itself (a corner is chosen); false = Kiln's toast, as before 0.2.23.</summary>
    public bool Own => Corner is >= PopupCorner.TopLeft and <= PopupCorner.BottomRight;

    public PopupSettings Clone() => (PopupSettings)MemberwiseClone();

    /// <summary>A copy with every value in its range: an unknown corner is the default, offsets 0-50 (not a number: 0),
    /// the size 50-200.</summary>
    public PopupSettings Normalized() => new()
    {
        Corner = Enum.IsDefined(Corner) ? Corner : PopupCorner.Default,
        OffsetX = float.IsFinite(OffsetX) ? Math.Clamp(OffsetX, 0, PopupLayout.MaxOffset) : 0,
        OffsetY = float.IsFinite(OffsetY) ? Math.Clamp(OffsetY, 0, PopupLayout.MaxOffset) : 0,
        Size = Math.Clamp(Size, PopupLayout.MinSize, PopupLayout.MaxSize),
    };

    /// <summary>"Reset position": Kiln's own place again; the size stays for the next corner.</summary>
    public PopupSettings ResetPosition() => new() { Corner = PopupCorner.Default, Size = Normalized().Size };

    /// <summary>The same place and size.</summary>
    public bool SameAs(PopupSettings o) =>
        o.Corner == Corner && o.OffsetX.Equals(OffsetX) && o.OffsetY.Equals(OffsetY) && o.Size == Size;
}

/// <summary>A note's box on the screen, in pixels, and the size it is drawn at (1 = Kiln's own, the UI scale apart).</summary>
public readonly record struct PopupBox(float X0, float Y0, float X1, float Y1, float Scale)
{
    public float Width => X1 - X0;
    public float Height => Y1 - Y0;
    public bool Contains(float x, float y) => x >= X0 && x <= X1 && y >= Y0 && y <= Y1;
}

public static class PopupLayout
{
    // Kiln's own note at UI scale 1 (UiEngine.DrawToasts): the box 28 px wider and 12 px taller than its text, the text
    // 16 px in and 6 px down, an accent bar 5 px wide on its left, corners rounded 5 px, 8 px between two notes. All of
    // it is multiplied by the UI scale and the player's size.
    public const float PadX = 28, PadY = 12, TextX = 16, TextY = 6, Bar = 5, Rounding = 5, BarRounding = 2, Gap = 8;

    /// <summary>The room between a corner's note and the screen's edges at offset 0 (UI scale 1; the size does not change
    /// it).</summary>
    public const float Edge = 20;

    /// <summary>The note's text at 100 % and UI scale 1, in pixels: the classic look's 16 px font, the size the note had up
    /// to 0.2.30. Kiln draws a mod made for mod API 0.2.35 or later in the game look (21 units per em at the game's UI
    /// scale), which made the note 1.3 to 1.9 times bigger in 0.2.31 and 0.2.32; 0.2.33 measures and draws at this size
    /// again (<see cref="TextPixels"/>), whatever look the note is drawn in.</summary>
    public const float ClassicFontPixels = 16;

    /// <summary>The classic text size in pixels at <paramref name="classicScale"/>, the display's UI scale (Ui.Scale outside any
    /// look: Kiln's base look, which is the classic one). Measure and draw the text at exactly this size (MeasureText and
    /// DrawText take one), times the box's <see cref="PopupBox.Scale"/> for the note's size.</summary>
    public static float TextPixels(float classicScale) => ClassicFontPixels * SafeScale(classicScale);

    /// <summary>The largest offset, in percent of the screen: from a corner, the note reaches the middle of the screen;
    /// past it the opposite corner is the one to pick.</summary>
    public const float MaxOffset = 50;

    public const int MinSize = 50, MaxSize = 200, DefaultSize = 100;

    /// <summary>The most notes the mod shows at once (Kiln shows up to 8 of its own).</summary>
    public const int MaxShown = 6;

    public static bool Right(PopupCorner c) => c is PopupCorner.TopRight or PopupCorner.BottomRight;
    public static bool Bottom(PopupCorner c) => c is PopupCorner.BottomLeft or PopupCorner.BottomRight;

    /// <summary>A note's box for text of <paramref name="text"/> pixels (at the UI's own font size) at
    /// <paramref name="size"/> percent: shrunk until it fits a screen it would not fit. Scale = the size it is drawn at.</summary>
    public static (float Width, float Height, float Scale) BoxSize((float Width, float Height) text, float uiScale, int size,
        float screenW, float screenH)
    {
        var s = SafeScale(uiScale);
        var w = Positive(text.Width) + PadX * s;   // at 100 %
        var h = Positive(text.Height) + PadY * s;
        var k = Math.Clamp(size, MinSize, MaxSize) / 100f;
        k = Math.Min(k, Math.Min(screenW / w, screenH / h));
        return (w * k, h * k, k);
    }

    /// <summary>Lays out the notes of <paramref name="texts"/> (newest first; each text's size at the UI's own font size)
    /// into <paramref name="boxes"/>: each one against its corner's side, the newest at the corner (moved by the
    /// offsets), older ones stacked away from the corner's edge as Kiln stacks its own (a bottom corner grows up, a top
    /// one down). Every box is fully on the screen: the newest is pushed back on when the offsets put it past an edge,
    /// a box wider or taller than the screen is shrunk, and a note with no room left (and every older one) is not
    /// shown. Returns how many boxes were laid out: 0 for the default place (Kiln draws its own) or no screen.</summary>
    public static int Layout(PopupSettings place, float screenW, float screenH, float uiScale,
        ReadOnlySpan<(float Width, float Height)> texts, Span<PopupBox> boxes)
    {
        if (!place.Own || !(screenW > 0) || !(screenH > 0) || !float.IsFinite(screenW) || !float.IsFinite(screenH))
            return 0;
        // Normalize scalars, not a settings copy, on the per-frame path.
        var size = Math.Clamp(place.Size, MinSize, MaxSize);
        var s = SafeScale(uiScale);
        var edge = Edge * s;
        var right = Right(place.Corner);
        var bottom = Bottom(place.Corner);
        var ox = Math.Clamp(Finite(place.OffsetX), 0, MaxOffset) / 100f * screenW;
        var oy = Math.Clamp(Finite(place.OffsetY), 0, MaxOffset) / 100f * screenH;
        var gap = Gap * s * size / 100f;
        var n = Math.Min(Math.Min(texts.Length, boxes.Length), MaxShown);
        var count = 0;
        var next = 0f;   // the edge the next older note goes against
        for (var i = 0; i < n; i++)
        {
            var (w, h, scale) = BoxSize(texts[i], s, size, screenW, screenH);
            var x0 = Math.Clamp(right ? screenW - edge - ox - w : edge + ox, 0, Math.Max(0, screenW - w));
            float y0;
            if (i == 0) y0 = Math.Clamp(bottom ? screenH - edge - oy - h : edge + oy, 0, Math.Max(0, screenH - h));
            else
            {
                y0 = bottom ? next - h : next;
                if (y0 < 0 || y0 + h > screenH) break;   // no room left on this side of the screen
            }
            next = bottom ? y0 - gap : y0 + h + gap;
            boxes[count++] = new PopupBox(x0, y0, x0 + w, y0 + h, scale);
        }
        return count;
    }

    /// <summary>(x0, y0) moved so a <paramref name="w"/> x <paramref name="h"/> box there is fully on the screen.</summary>
    public static (float X, float Y) OnScreen(float x0, float y0, float w, float h, float screenW, float screenH) =>
        (Math.Clamp(Finite(x0), 0, Math.Max(0, screenW - w)), Math.Clamp(Finite(y0), 0, Math.Max(0, screenH - h)));

    /// <summary>The place of a note dropped at (x0, y0) with a <paramref name="w"/> x <paramref name="h"/> box (Move on
    /// screen): the corner of the screen's quarter its middle is in, and its distance from that corner in percent
    /// (0.01 steps). Dropped closer to an edge than <see cref="Edge"/>, it sits at the edge's room. The size is kept.</summary>
    public static PopupSettings PlaceAt(float x0, float y0, float w, float h, float screenW, float screenH, float uiScale, int size)
    {
        if (!(screenW > 0) || !(screenH > 0)) return new PopupSettings { Corner = PopupCorner.BottomRight, Size = size }.Normalized();
        (x0, y0) = OnScreen(x0, y0, w, h, screenW, screenH);
        var edge = Edge * SafeScale(uiScale);
        var right = x0 + w / 2 >= screenW / 2;
        var bottom = y0 + h / 2 >= screenH / 2;
        var dx = right ? screenW - edge - (x0 + w) : x0 - edge;
        var dy = bottom ? screenH - edge - (y0 + h) : y0 - edge;
        var corner = (right, bottom) switch
        {
            (false, false) => PopupCorner.TopLeft,
            (true, false) => PopupCorner.TopRight,
            (false, true) => PopupCorner.BottomLeft,
            _ => PopupCorner.BottomRight,
        };
        return new PopupSettings { Corner = corner, OffsetX = Percent(dx, screenW), OffsetY = Percent(dy, screenH), Size = size }
            .Normalized();
    }

    private static float Percent(float d, float total) => Math.Clamp(MathF.Round(d / total * 100f, 2), 0, MaxOffset);
    /// <summary>A UI scale that is positive and finite (1 for anything else).</summary>
    public static float SafeScale(float s) => s > 0 && float.IsFinite(s) ? s : 1f;
    private static float Positive(float v) => v > 0 && float.IsFinite(v) ? v : 0;
    private static float Finite(float v) => float.IsFinite(v) ? v : 0;
}
