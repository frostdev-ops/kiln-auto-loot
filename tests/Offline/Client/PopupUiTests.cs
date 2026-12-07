// SPDX-License-Identifier: MIT
// Drives the 31.35 SDK's real UiDraw wrapper against a small, offline native table.
using System.Reflection;
using System.Runtime.InteropServices;
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Client;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Offline;

[CollectionDefinition("Popup UI", DisableParallelization = true)]
public sealed class PopupUiCollection;

[Collection("Popup UI")]
public sealed class PopupUiTests
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static SettingsWindow Window(SkippedPopup popup)
    {
        var data = new Data();
        var link = new SettingsLink(new KilnAutoLoot.Server.LootServer(data));
        return new SettingsWindow(data, link, new WindowKeys(() => "F8", () => "F9", () => "", () => "F11", () => []),
            new FocusNotes(), _ => { }, new SalvagePanel(data, (_, _) => { }, () => false), new SightRayOverlay(), popup);
    }

    private static Action<UiDraw, float> PopupDraw(SettingsWindow window) => typeof(SettingsWindow)
        .GetMethod("DrawPopupPlace", Private)!.CreateDelegate<Action<UiDraw, float>>(window);

    [Theory]
    [InlineData("close")]
    [InlineData("collapse")]
    [InlineData("tab")]
    public void Hiding_popup_controls_saves_an_active_numeric_edit(string hide)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, a => { a(); return true; }, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft });
            var window = Window(popup);
            try
            {
                using (var ui = new FakeUi())
                {
                    ui.FloatEdit = (id, value) => id == "##offsetX" ? 12.5f : value;
                    PopupDraw(window)(ui.Draw, 16);
                }
                Assert.Equal(12.5f, popup.Current.OffsetX);
                Assert.Equal(0, popup.Saved.OffsetX);
                if (hide == "close") window.Close();
                else
                {
                    using var ui = new FakeUi();
                    ui.HeaderOpen = false;
                    ui.TabsOpen = false;
                    if (hide == "collapse") PopupDraw(window)(ui.Draw, 16);
                    else typeof(SettingsWindow).GetMethod("DrawWindow", Private)!.CreateDelegate<Action<UiDraw>>(window)(ui.Draw);
                }
                Assert.Equal(12.5f, popup.Saved.OffsetX);
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Fact]
    public void Normal_navigation_can_increase_the_note_size()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, a => { a(); return true; }, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft });
            var window = Window(popup);
            try
            {
                using var ui = new FakeUi();
                ui.FloatEdit = (id, value) => id == "##size" ? value + 1.5f : value;
                ui.IntEdit = (id, value) => id == "##size" ? value + 1 : value;
                var draw = PopupDraw(window);
                for (var i = 0; i < 4; i++) draw(ui.Draw, 16);
                Assert.True(popup.Current.Size > 100, $"Size remained {popup.Current.Size}% after four right steps");
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Fact]
    public void Moving_the_note_does_not_draw_editable_settings_under_it()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, _ => true, () => "sample");
            var window = Window(popup);
            popup.SetMoving(true);
            try
            {
                using var ui = new FakeUi();
                typeof(SettingsWindow).GetMethod("DrawWindow", Private)!.CreateDelegate<Action<UiDraw>>(window)(ui.Draw);
                Assert.Equal(0, ui.SliderCalls);
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Fact]
    public void Drawing_a_live_note_does_not_allocate_scratch_arrays_or_settings()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => false, _ => true, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft });
            popup.Show("Skipped: Twigs", ToastKind.Info);
            try
            {
                using var ui = new FakeUi();
                var draw = typeof(SkippedPopup).GetMethod("DrawNow", Private)!.CreateDelegate<Action<UiDraw>>(popup);
                for (var i = 0; i < 100; i++) draw(ui.Draw);
                var before = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < 1_000; i++) draw(ui.Draw);
                var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.Equal(0, bytes);
                Assert.True(ui.Rectangles > 0);   // measured a live draw, not the unsubscribed idle path
            }
            finally { popup.Stop(); }
        });
    }

    // 0.2.33: Kiln draws a mod made for mod API 0.2.35 or later in the game look (21 units per em at the game's own UI scale),
    // so the note, drawn outside any window where ClassicLook cannot reach it, came out 1.3 to 1.9 times its 0.2.30 size
    // (HTR, 12-07). Here the game look is 31.5 px at scale 1.5 and the classic look 20 px at the display's 1.25.
    private static readonly LookModel GameLookIsBigger = new(ClassicScale: 1.25f, GameScale: 1.5f);

    [Theory]
    [InlineData(100)]
    [InlineData(50)]
    [InlineData(200)]
    public void The_note_is_drawn_at_its_0_2_30_size_not_the_game_looks(int size)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => false, _ => true, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft, Size = size });
            popup.Show("Skipped: Twigs", ToastKind.Info);   // 14 characters
            try
            {
                using var ui = new FakeUi(GameLookIsBigger);
                typeof(SkippedPopup).GetMethod("DrawNow", Private)!.CreateDelegate<Action<UiDraw>>(popup)(ui.Draw);
                Assert.Equal(0, ui.LooksOn);   // the look it pushed is off again
                // 0.2.30 at 100 %: the font 16 px * 1.25 = 20 px, the text 14 * 10 = 140 px wide; the box 28 * 1.25 = 35 px wider
                // and 12 * 1.25 = 15 px taller, 20 * 1.25 = 25 px from the corner, the text 20 px in and 7.5 px down, the
                // bar 6.25 px wide, the corners 6.25 px round; the size setting multiplies all of it
                var k = size / 100f;
                var text = Assert.Single(ui.Texts);
                Assert.Equal("Skipped: Twigs", text.Text);
                Assert.Equal(20f * k, text.Size, 3);
                Assert.Equal(25f + 20f * k, text.X, 3);
                Assert.Equal(25f + 7.5f * k, text.Y, 3);
                Assert.Equal(2, ui.Rects.Count);
                var (x0, y0, x1, y1, rounding) = ui.Rects[0];
                Assert.Equal(25f, x0, 3);
                Assert.Equal(25f, y0, 3);
                Assert.Equal(25f + (140f + 35f) * k, x1, 3);
                Assert.Equal(25f + (20f + 15f) * k, y1, 3);
                Assert.Equal(6.25f * k, rounding, 3);
                var bar = ui.Rects[1];
                Assert.Equal(25f + 6.25f * k, bar.X1, 3);
                Assert.Equal(y1, bar.Y1, 3);
            }
            finally { popup.Stop(); }
        });
    }

    [Fact]
    public void Stacked_notes_and_their_gap_keep_the_0_2_30_size_too()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => false, _ => true, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.BottomRight, Size = 150 });
            popup.Show("Skipped: Twigs", ToastKind.Info);
            popup.Show("Skipped: Logs", ToastKind.Info);   // 13 characters, the newest: at the corner
            try
            {
                using var ui = new FakeUi(GameLookIsBigger);
                typeof(SkippedPopup).GetMethod("DrawNow", Private)!.CreateDelegate<Action<UiDraw>>(popup)(ui.Draw);
                var boxes = ui.Rects.Where((_, i) => i % 2 == 0).ToList();   // each note: its box, then its bar
                Assert.Equal(2, boxes.Count);
                // 1.5 * (130 + 35) = 247.5 wide, 1.5 * 35 = 52.5 high, against the corner's 25 px of room
                Assert.Equal(1920f - 25f, boxes[0].X1, 3);
                Assert.Equal(1080f - 25f, boxes[0].Y1, 3);
                Assert.Equal(247.5f, boxes[0].X1 - boxes[0].X0, 3);
                Assert.Equal(52.5f, boxes[0].Y1 - boxes[0].Y0, 3);
                // the older one above it, 8 * 1.25 * 1.5 = 15 px between, as wide as its own text
                Assert.Equal(boxes[0].Y0 - 15f, boxes[1].Y1, 3);
                Assert.Equal(1920f - 25f, boxes[1].X1, 3);
                Assert.Equal(1.5f * (140f + 35f), boxes[1].X1 - boxes[1].X0, 3);
                Assert.All(ui.Texts, t => Assert.Equal(30f, t.Size, 3));   // 20 px * 150 %
            }
            finally { popup.Stop(); }
        });
    }

    [Fact]
    public void Closing_F8_during_a_drag_clears_the_grab_and_unsaved_preview()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var open = true;
            var popup = new SkippedPopup(() => open, _ => true, () => "sample");
            popup.SetMoving(true);
            popup.Preview(new PopupSettings { Corner = PopupCorner.TopLeft, OffsetX = 10 });
            typeof(SkippedPopup).GetField("_drag", Private)!.SetValue(popup, (1f, 1f, 228f, 28f));
            try
            {
                open = false;
                using var ui = new FakeUi();
                typeof(SkippedPopup).GetMethod("DrawNow", Private)!.CreateDelegate<Action<UiDraw>>(popup)(ui.Draw);
                Assert.False(popup.Moving);
                Assert.Null(typeof(SkippedPopup).GetField("_drag", Private)!.GetValue(popup));
                Assert.True(popup.Current.SameAs(popup.Saved));
            }
            finally { popup.Stop(); }
        });
    }

    // Pointers are installed only while this nonparallel collection runs, then restored before freeing the table.
    private sealed class FakeUi : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private readonly struct Text(nint data, nuint length)
        {
            private readonly nint _data = data;
            private readonly nuint _length = length;
            public int Length => checked((int)_length);
            public override string ToString() => Marshal.PtrToStringUTF8(_data, checked((int)_length)) ?? "";
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Nothing();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void TextOut(Text text);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ColorText(uint color, Text text);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Button(Text text, float w, float h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Small(Text text);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Header(Text text, uint flags);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte FloatSlider(Text text, ref float value, float min, float max);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte IntSlider(Text text, ref int value, int min, int max);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Pair(float x, float y);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte BoolQuery();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void TextSize(Text text, float size, ref float width, ref float height);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Rect(float x0, float y0, float x1, float y1, uint color, float rounding, int filled);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DrawText(float x, float y, uint color, float size, Text text);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PushStyle(uint style);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate float ScaleHere();
        private readonly List<Delegate> _callbacks = [];
        private readonly FieldInfo _field;
        private readonly object? _previous;
        private readonly nint _table;
        private readonly Type _type;
        public readonly UiDraw Draw = (UiDraw)Activator.CreateInstance(typeof(UiDraw), nonPublic: true)!;
        public Func<string, float, float>? FloatEdit;
        public Func<string, int, int>? IntEdit;
        public int SliderCalls, Rectangles;
        public bool HeaderOpen = true, TabsOpen = true;
        // With a LookModel (below) the fake also keeps what was drawn, in order, and answers sizes and scales like Kiln does.
        public readonly List<(float X, float Y, string Text, float Size)> Texts = [];
        public readonly List<(float X0, float Y0, float X1, float Y1, float Rounding)> Rects = [];
        public int LooksOn;   // looks pushed now (ui.Look scopes not yet disposed)
        private readonly LookModel? _model;
        private readonly nint _chromeTable;
        private readonly Type? _chrome;

        public unsafe FakeUi(LookModel? model = null)
        {
            _model = model;
            var native = typeof(UiDraw).Assembly.GetType("Kiln.UiNative")!;
            _type = native.GetNestedType("Table", BindingFlags.Public)!;
            _field = native.GetField("_table", BindingFlags.Static | BindingFlags.NonPublic)!;
            _previous = _field.GetValue(null);
            var length = Marshal.SizeOf(_type);
            _table = Marshal.AllocHGlobal(length);
            Marshal.Copy(new byte[length], 0, _table, length);
            // Unused Cdecl queries answer false; unused drawing calls do nothing.
            foreach (var field in _type.GetFields().Where(f => f.FieldType.IsFunctionPointer))
                Put(field.Name, new BoolQuery(() => 0));
            Put("Text", new TextOut(_ => { }));
            Put("TextWrapped", new TextOut(_ => { }));
            Put("TextDisabled", new TextOut(_ => { }));
            Put("TextColored", new ColorText((_, _) => { }));
            Put("SetTooltip", new TextOut(_ => { }));
            Put("Button", new Button((_, _, _) => 0));
            Put("SmallButton", new Small(_ => 0));
            Put("CollapsingHeader", new Header((_, _) => HeaderOpen ? (byte)1 : (byte)0));
            Put("SliderFloat", new FloatSlider((Text text, ref float value, float min, float max) =>
            {
                SliderCalls++;
                var next = Math.Clamp(FloatEdit?.Invoke(text.ToString(), value) ?? value, min, max);
                var changed = next != value;
                value = next;
                return changed ? (byte)1 : (byte)0;
            }));
            Put("SliderInt", new IntSlider((Text text, ref int value, int min, int max) =>
            {
                SliderCalls++;
                var next = Math.Clamp(IntEdit?.Invoke(text.ToString(), value) ?? value, min, max);
                var changed = next != value;
                value = next;
                return changed ? (byte)1 : (byte)0;
            }));
            Put("SameLine", new Pair((_, _) => { }));
            Put("IsItemHovered", new BoolQuery(() => 0));
            Put("Spacing", new Nothing(() => { }));
            Put("Separator", new Nothing(() => { }));
            Put("BeginTabBar", new Small(_ => TabsOpen ? (byte)1 : (byte)0));
            Put("BeginTabItem", new Small(_ => 1));
            Put("EndTabItem", new Nothing(() => { }));
            Put("EndTabBar", new Nothing(() => { }));
            Put("PushId", new TextOut(_ => { }));
            Put("PopId", new Nothing(() => { }));
            Put("TextSize", new TextSize((Text _, float _, ref float width, ref float height) => { width = 200; height = 16; }));
            Put("DrawRect", new Rect((_, _, _, _, _, _, _) => Rectangles++));
            var frameField = typeof(UiDraw).GetField("Frame", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var frame = Activator.CreateInstance(frameField.FieldType)!;
            frameField.FieldType.GetField("Width")!.SetValue(frame, 1920f);
            frameField.FieldType.GetField("Height")!.SetValue(frame, 1080f);
            frameField.FieldType.GetField("DpiScale")!.SetValue(frame, model?.ClassicScale ?? 1f);
            frameField.SetValue(Draw, frame);
            if (model is { } m)
            {
                // The table answers like the game's kiln.ui does inside and outside a look: a pushed look (ui.Look) is the
                // game look, with its larger font at its own scale; outside any look it is the classic look at the display's
                // scale (kiln.ui.chrome's scale_here), which is where a Ui.Frame handler runs.
                Marshal.WriteInt32(_table, length);   // the whole table is there (UiNative.HasGameUi), so Look pushes
                Put("PushStyle", new PushStyle(_ => LooksOn++));
                Put("PopStyle", new Nothing(() => LooksOn--));
                Put("TextSize", new TextSize((Text text, float size, ref float width, ref float height) =>
                {
                    var px = size > 0 ? size : LooksOn > 0 ? m.GameFontPixels : m.ClassicFontPixels;
                    width = 0.5f * px * text.Length;   // every glyph half an em wide
                    height = px;
                }));
                Put("DrawRect", new Rect((x0, y0, x1, y1, _, rounding, _) =>
                {
                    Rectangles++;
                    Rects.Add((x0, y0, x1, y1, rounding));
                }));
                Put("DrawText", new DrawText((x, y, _, size, text) =>
                    Texts.Add((x, y, text.ToString(), size > 0 ? size : LooksOn > 0 ? m.GameFontPixels : m.ClassicFontPixels))));
                _chrome = typeof(UiDraw).Assembly.GetType("Kiln.ChromeNative")!;
                var chromeType = _chrome.GetNestedType("Table", BindingFlags.Public)!;
                var chromeLength = Marshal.SizeOf(chromeType);
                _chromeTable = Marshal.AllocHGlobal(chromeLength);
                Marshal.Copy(new byte[chromeLength], 0, _chromeTable, chromeLength);
                Marshal.WriteInt32(_chromeTable, chromeLength);
                var scaleHere = new ScaleHere(() => LooksOn > 0 ? m.GameScale : m.ClassicScale);
                _callbacks.Add(scaleHere);
                Marshal.WriteIntPtr(_chromeTable + (int)Marshal.OffsetOf(chromeType, "ScaleHere"), Marshal.GetFunctionPointerForDelegate(scaleHere));
                var chromeTable = _chromeTable;
                _chrome.GetField("_table", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, new Lazy<nint>(() => chromeTable));
            }
            _field.SetValue(null, Pointer.Box((void*)_table, _field.FieldType));
        }

        private void Put(string name, Delegate callback)
        {
            _callbacks.Add(callback);
            Marshal.WriteIntPtr(_table + (int)Marshal.OffsetOf(_type, name), Marshal.GetFunctionPointerForDelegate(callback));
        }

        public void Dispose()
        {
            _field.SetValue(null, _previous);
            if (_chrome is not null)
            {
                _chrome.GetMethod("ResetForTests", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
                Marshal.FreeHGlobal(_chromeTable);
            }
            Marshal.FreeHGlobal(_table);
            GC.KeepAlive(_callbacks);
        }
    }

    /// <summary>The numbers of a screen where Kiln's game look is larger than the classic look: the classic look is a 16 px font
    /// at the display's scale (what 0.2.30 drew the note in), the game look 21 units per em at the game's own UI scale.</summary>
    private sealed record LookModel(float ClassicScale, float GameScale)
    {
        public float ClassicFontPixels => 16f * ClassicScale;
        public float GameFontPixels => 21f * GameScale;
    }
}
