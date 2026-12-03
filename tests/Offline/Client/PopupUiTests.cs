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

        public unsafe FakeUi()
        {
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
            frameField.FieldType.GetField("DpiScale")!.SetValue(frame, 1f);
            frameField.SetValue(Draw, frame);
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
            Marshal.FreeHGlobal(_table);
            GC.KeepAlive(_callbacks);
        }
    }
}
