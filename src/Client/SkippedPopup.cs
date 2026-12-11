// SPDX-License-Identifier: MIT
// The Skipped note where the player put it (0.2.23, HadToRegister's ask). At the default place it is Kiln's own toast,
// exactly as before (ClientPart.Toast). With a corner chosen the mod draws it itself, in the look of Kiln's toast (the
// player's colours and font, the same box, bar and fade), at the place and size of kiln-auto-loot-popup-client.json
// (Core/PopupPlace). Its text is the classic 16 px at the display's UI scale again (0.2.33: PopupLayout.TextPixels), not
// the game look's larger one that Kiln gives a mod made for mod API 0.2.35 or later (0.2.31 and 0.2.32); the player's size
// percent applies on top.
// Move on screen: while the F8 window is open a sample note shows at its place and the player drags it with the mouse;
// let go, the place is saved. A change in the window shows the sample for a moment too.
// Threads: Show from any thread (the notices); Draw on the render thread (Ui.Frame, subscribed only while something is
// to be drawn, so the overlay does not draw every frame for nothing); the window's calls on the render thread; the
// file on the tick thread (Start, SaveNow).
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Client;

/// <param name="windowOpen">The F8 window is open (the sample note shows only then).</param>
/// <param name="post">Runs work on the tick thread (SettingsLink.Post); false when it cannot.</param>
/// <param name="sampleText">The sample note's text, in the player's language and with their menu key.</param>
internal sealed class SkippedPopup(Func<bool> windowOpen, Func<Action, bool> post, Func<string> sampleText)
{
    /// <summary>How long a change in the window shows the sample note.</summary>
    internal const long SampleMs = 2500;

    private readonly object _lock = new();
    private readonly List<(string Text, ToastKind Kind, long Start)> _notes = new(PopupLayout.MaxShown);   // oldest first
    private readonly (string Text, ToastKind Kind, long Start)[] _frameNotes = new (string, ToastKind, long)[PopupLayout.MaxShown + 1];
    private readonly PopupSettings _defaultMove = new() { Corner = PopupCorner.BottomRight };
    private string _sampleText = "";
    private long _revision, _pendingRevision;
    private ModConfig<PopupSettings>? _config;
    private volatile PopupSettings _saved = new();
    private volatile PopupSettings? _preview;   // the window's edit not saved yet (a slider held, a drag)
    private Action<UiDraw>? _handler;           // subscribed to Ui.Frame while not null
    private long _sampleUntil;
    private bool _moving;
    private (float GrabX, float GrabY, float W, float H)? _drag;
    private bool _wasHeld;
    private bool _failed;

    /// <summary>The place in use (any thread): the window's edit while one is held, else the saved one.</summary>
    public PopupSettings Current => _preview ?? _saved;

    /// <summary>The saved place (any thread).</summary>
    public PopupSettings Saved => _saved;

    /// <summary>The last failure to save the place, or null (any thread).</summary>
    public volatile string? SaveError;

    /// <summary>The mod draws the Skipped note itself (a corner is chosen).</summary>
    public bool Own => Current.Own;

    /// <summary>Move on screen is on (render thread).</summary>
    public bool Moving
    {
        get
        {
            lock (_lock) return _moving;
        }
    }

    /// <summary>True while an uncommitted slider or drag edit is active (render/any thread).</summary>
    internal bool HasPreview => _preview is not null;

    /// <summary>The resolved config file path on disk (Kiln's active config folder), or null before <see cref="Start"/>.</summary>
    internal string? FilePath => _config?.FilePath;

    /// <summary>A Kiln server sets some of the note's place or size while connected (its locked settings): the window shows
    /// them read-only. Any thread.</summary>
    internal bool FromServer => _config is { } c && c.ServerValues.Count > 0;

    /// <summary>Tick thread (ClientPart.Start): kiln-auto-loot-popup-client.json in Kiln's active config folder
    /// (the launcher profile's config/ folder, or kiln/config/ without a profile).</summary>
    public void Start()
    {
        try
        {
            _config = Config.Register<PopupSettings>(ConfigKind.Client, "popup");
            _config.Changed += OnFileChanged;
            _saved = _config.Value.Normalized();
            AutoLootMod.ModContext?.Log.Info($"popup: {_config.FilePath} (corner={_saved.Corner}, size={_saved.Size}%)");
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            SaveError = $"Kiln Auto Loot: cannot read the Skipped note's place ({e.Message})";
            AutoLootMod.ModContext?.Log.Warn(SaveError);
            _config = null;
        }
    }

    public void Stop()
    {
        if (_config is not null) _config.Changed -= OnFileChanged;
        _config = null;
        lock (_lock)
        {
            _notes.Clear();
            ClearPendingLocked();
            Unsubscribe();
        }
    }

    private void OnFileChanged(ConfigChangedEvent _)
    {
        lock (_lock)
            if (_pendingRevision == 0 && _config is { } c) _saved = c.Value.Normalized();
    }

    // ---------------------------------------------------------------- notes (any thread)

    /// <summary>Shows a Skipped note in the player's corner (the caller sends it to Kiln's toast at the default place).</summary>
    public void Show(string text, ToastKind kind)
    {
        lock (_lock)
        {
            if (_notes.Count >= PopupLayout.MaxShown) _notes.RemoveAt(0);
            _notes.Add((text, kind, Environment.TickCount64));
            Subscribe();
        }
    }

    // ---------------------------------------------------------------- the window (render thread)

    /// <summary>Move on screen on or off. On, the sample note shows at its place until the window closes.</summary>
    public void SetMoving(bool on)
    {
        lock (_lock)
        {
            if (!on && _moving) _preview = null;
            _moving = on;
            _drag = null;
            _wasHeld = true;   // a button still down from the click that turned it on grabs nothing
            if (on)
            {
                _sampleText = sampleText();
                Subscribe();
            }
        }
    }

    /// <summary>Discards any uncommitted move or preview edit (when the window closed outside <see cref="SettingsWindow.Close"/>).</summary>
    internal void DiscardPending()
    {
        lock (_lock) ClearPendingLocked();
    }

    private void ClearPendingLocked()
    {
        _moving = false;
        _drag = null;
        _preview = null;
    }

    /// <summary>The window's edit while a slider is held: drawn, not saved.</summary>
    public void Preview(PopupSettings edit)
    {
        _preview = edit.Normalized();
        ShowSample();
    }

    /// <summary>Saves a place (the file on the tick thread); it is in use at once.</summary>
    public void Commit(PopupSettings place)
    {
        var next = place.Normalized();
        long revision;
        lock (_lock)
        {
            revision = _pendingRevision = ++_revision;
            _saved = next;
            _preview = null;
        }
        ShowSample();
        if (!post(() => SaveNow(next, revision)))
        {
            lock (_lock)
                if (_pendingRevision == revision) _pendingRevision = 0;
            SaveError = "Kiln Auto Loot: the Skipped note's place is not saved (no scheduler yet)";
        }
    }

    /// <summary>Tick thread: every changed entry of the file (all or nothing per entry, as Kiln's TrySet).</summary>
    internal bool SaveNow(PopupSettings place) => SaveNow(place, 0);

    private bool SaveNow(PopupSettings place, long revision)
    {
        if (_config is not { } c) return false;
        string? failed = null;
        foreach (var (path, value) in SettingValues.Changed(c.Value, place.Normalized()))
            if (!c.TrySet(path, value, out var error)) failed ??= error;
        SaveError = failed ?? c.LastWriteError;
        lock (_lock)
        {
            // File callbacks and earlier queued writes must not undo a newer optimistic edit.
            if (_pendingRevision == revision)
            {
                _pendingRevision = 0;
                _saved = c.Value.Normalized();
            }
        }
        return SaveError is null;
    }

    private void ShowSample()
    {
        lock (_lock)
        {
            _sampleText = sampleText();
            _sampleUntil = Environment.TickCount64 + SampleMs;
            Subscribe();
        }
    }

    // ---------------------------------------------------------------- drawing (render thread)

    private void Subscribe()
    {
        if (_handler is not null) return;
        _handler = Draw;
        Ui.Frame += _handler;
    }

    private void Unsubscribe()
    {
        if (_handler is null) return;
        Ui.Frame -= _handler;
        _handler = null;
    }

    private void Draw(UiDraw ui)
    {
        try
        {
            DrawNow(ui);
        }
        catch (Exception e)
        {
            if (!_failed) AutoLootMod.ModContext?.Log.Error(e, "Kiln Auto Loot: drawing the Skipped note failed");
            _failed = true;
            lock (_lock)
            {
                _notes.Clear();
                ClearPendingLocked();
                Unsubscribe();
            }
        }
    }

    private void DrawNow(UiDraw ui)
    {
        var now = Environment.TickCount64;
        var open = windowOpen();
        PopupSettings place;
        bool moving, sample;
        int count;
        lock (_lock)
        {
            for (var n = _notes.Count - 1; n >= 0; n--)
                if (now - _notes[n].Start >= NoticeText.ToastMs) _notes.RemoveAt(n);
            if (!open) ClearPendingLocked();
            moving = _moving;
            place = Current;
            var own = place.Own;
            sample = open && (moving || (own && now < _sampleUntil));
            if (!own) _notes.Clear();   // back at Kiln's place: Kiln shows the next ones
            if (_notes.Count == 0 && !sample)
            {
                Unsubscribe();
                return;
            }
            count = 0;
            if (sample) _frameNotes[count++] = (_sampleText, ToastKind.Info, long.MinValue);   // the sample does not fade
            for (var n = _notes.Count - 1; n >= 0; n--) _frameNotes[count++] = _notes[n];   // newest first
        }
        // Move on screen from Kiln's place starts in the bottom right corner (where HadToRegister wanted it).
        if (!place.Own)
        {
            _defaultMove.Size = place.Size;
            place = _defaultMove;
        }

        // The note keeps the size it had up to 0.2.30: the classic look's 16 px text at the display's UI scale. Kiln draws a mod
        // made for mod API 0.2.35 or later in the game look (21 units per em at the game's UI scale), so the look's own font
        // size and Ui.Scale would make it 1.3 to 1.9 times bigger (0.2.31). A Ui.Frame handler runs in Kiln's base look, the
        // classic one at the display's scale: read the scale here, before the look is pushed, and measure and draw at that
        // size in pixels (MeasureText and DrawText take one). Box, edges, gaps and dragging all use this scale too.
        var s = PopupLayout.SafeScale(ui.Scale);
        var fs = PopupLayout.TextPixels(s);   // one line of text at 100 %
        using (ui.Look(UiStyle.Player))   // the player's colours and font, as Kiln's toasts
        {
            Span<(float Width, float Height)> sizes = stackalloc (float, float)[count];
            for (var t = 0; t < count; t++) sizes[t] = ui.MeasureText(_frameNotes[t].Text, fs);
            Span<PopupBox> boxes = stackalloc PopupBox[count];
            var shown = PopupLayout.Layout(place, ui.Width, ui.Height, s, sizes, boxes);
            if (sample && shown > 0 && moving) DragSample(ui, boxes[0], place.Size, s);
            var p = ui.Palette;
            var night = Darker(p.WindowBackground, 0.69f);
            for (var b = 0; b < shown; b++)
            {
                var box = boxes[b];
                var k = box.Scale * s;
                var note = _frameNotes[b];
                var alpha = note.Start == long.MinValue ? (byte)255 : Fade(now - note.Start);
                var accent = note.Kind switch { ToastKind.Success => p.Ok, ToastKind.Warning => p.Attention, ToastKind.Error => p.Warning, _ => p.Accent };
                ui.DrawRect(box.X0, box.Y0, box.X1, box.Y1, night.WithAlpha((byte)(alpha * 0.88f)), PopupLayout.Rounding * k);
                ui.DrawRect(box.X0, box.Y0, box.X0 + PopupLayout.Bar * k, box.Y1, accent.WithAlpha(alpha), PopupLayout.BarRounding * k);
                ui.DrawText(box.X0 + PopupLayout.TextX * k, box.Y0 + PopupLayout.TextY * k, note.Text, p.Text.WithAlpha(alpha), fs * box.Scale);
                if (note.Start == long.MinValue && moving)   // the sample: an outline says it can be dragged
                    ui.DrawRect(box.X0, box.Y0, box.X1, box.Y1, accent, PopupLayout.Rounding * k, filled: false);
            }
        }
    }

    /// <summary>Move on screen: a press on the sample grabs it, the pointer moves it (kept on the screen), letting go
    /// saves where it is.</summary>
    private void DragSample(UiDraw ui, PopupBox box, int size, float uiScale)
    {
        var pointer = ui.Pointer;
        var held = ui.ButtonHeld(UiMouseButton.Left);
        (float GrabX, float GrabY, float W, float H)? drag;
        lock (_lock)
        {
            if (_drag is null && held && !_wasHeld && pointer is { } down && box.Contains(down.X, down.Y))
                _drag = (down.X - box.X0, down.Y - box.Y0, box.Width, box.Height);
            _wasHeld = held;
            drag = _drag;
            if (drag is not null && !held) _drag = null;
        }
        if (drag is not { } d) return;
        if (held && pointer is { } at)
        {
            var (x0, y0) = PopupLayout.OnScreen(at.X - d.GrabX, at.Y - d.GrabY, d.W, d.H, ui.Width, ui.Height);
            _preview = PopupLayout.PlaceAt(x0, y0, d.W, d.H, ui.Width, ui.Height, uiScale, size);
        }
        else if (!held && _preview is { } dropped) Commit(dropped);
    }

    /// <summary>Kiln's toast fade: in over 0.2 s, out over the last 0.5 s.</summary>
    internal static byte Fade(long ageMs)
    {
        var left = (NoticeText.ToastMs - ageMs) / 1000.0;
        var a = 255 * Math.Min(1, left / 0.5) * Math.Min(1, ageMs / 1000.0 / 0.2);
        return (byte)Math.Clamp(a, 0, 255);
    }

    private static Color Darker(Color c, float k) =>
        new((byte)Math.Clamp(MathF.Round(c.R * k), 0, 255), (byte)Math.Clamp(MathF.Round(c.G * k), 0, 255),
            (byte)Math.Clamp(MathF.Round(c.B * k), 0, 255));
}
