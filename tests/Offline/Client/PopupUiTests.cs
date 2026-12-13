// SPDX-License-Identifier: MIT
// Drives the SDK's real UiDraw wrapper against a small, offline native table.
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

    [Fact]
    public void F8_preview_uses_the_notes_display_scale_inside_a_larger_window()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, _ => true, () => "sample");
            var window = Window(popup);
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft, Size = 100 });
            try
            {
                using var ui = new FakeUi(new LookModel(1f, 2f), withLayout: true);
                using (ui.Draw.Look(UiStyle.Player))
                {
                    PopupDraw(window)(ui.Draw, 32f);
                    // The 384 x 216 preview is 1/5 of the 1920 x 1080 frame. The actual note has
                    // a 20 px edge and is 16 px of text + 12 px of padding, independent of F8.
                    var box = Assert.Single(ui.PreviewRects);
                    Assert.Equal(4f, box.Top, 3);
                    Assert.Equal(5.6f, box.Height, 3);
                    Assert.Equal(2f, ui.Draw.Scale);
                }
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Theory]
    [InlineData(1f, 1f, 480f)]
    [InlineData(1.25f, 1.5f, 720f)]
    [InlineData(1f, 2f, 960f)]
    public void F8_keeps_its_compact_layout_at_the_active_window_scale(float dpi, float scale, float width)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, _ => true, () => "sample");
            var window = Window(popup);
            try
            {
                using var ui = new FakeUi(new LookModel(dpi, scale), withLayout: true) { TabsOpen = false };
                var draw = typeof(SettingsWindow).GetMethod("DrawWindow", Private)!.CreateDelegate<Action<UiDraw>>(window);
                using (ui.Draw.Look(UiStyle.Player))
                {
                    draw(ui.Draw);
                    Assert.Equal(width, ui.ContentWidth);
                    Assert.Equal(16f * scale, ui.ContentFont);
                    Assert.Equal((10f * scale, 6f * scale), ui.ContentPadding);
                    Assert.Equal(0, ui.VarDepth);
                    Assert.Equal(21f * scale, ui.Draw.Cursor.FontSize);  // font restored for the next draw
                }
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Theory]
    [InlineData("close")]
    [InlineData("collapse")]
    [InlineData("tab")]
    [InlineData("move")]
    public void Hiding_popup_controls_saves_an_active_numeric_edit(string hide)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, a => { a(); return true; }, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft, Size = 100 });
            var window = Window(popup);
            try
            {
                using (var ui = new FakeUi())
                {
                    ui.FloatEdit = (id, value) => id == "##offsetX" ? 12.5f : value;
                    ui.IntEdit = (id, value) => id == "##size" ? 135 : value;
                    PopupDraw(window)(ui.Draw, 16);
                }
                Assert.Equal(12.5f, popup.Current.OffsetX);
                Assert.Equal(135, popup.Current.Size);
                Assert.Equal(0, popup.Saved.OffsetX);
                Assert.Equal(100, popup.Saved.Size);
                if (hide == "close") window.Close();
                else if (hide == "move")
                {
                    using var ui = new FakeUi();
                    ui.ButtonClick = id => id.Contains("###popupMove", StringComparison.Ordinal);
                    PopupDraw(window)(ui.Draw, 16);
                    Assert.True(popup.Moving);
                }
                else
                {
                    using var ui = new FakeUi();
                    ui.HeaderOpen = false;
                    ui.TabsOpen = false;
                    if (hide == "collapse") PopupDraw(window)(ui.Draw, 16);
                    else typeof(SettingsWindow).GetMethod("DrawWindow", Private)!.CreateDelegate<Action<UiDraw>>(window)(ui.Draw);
                }
                Assert.Equal(12.5f, popup.Saved.OffsetX);
                Assert.Equal(135, popup.Saved.Size);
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
                ui.IntEdit = (id, value) => id == "##size" ? value + 1 : value;
                var draw = PopupDraw(window);
                for (var i = 0; i < 4; i++) draw(ui.Draw, 16);
                Assert.Equal(104, popup.Current.Size);
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Fact]
    public void Size_slider_uses_real_percent_bounds_so_typing_or_fast_stepping_cannot_multiply_by_five()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, a => { a(); return true; }, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft, Size = PopupLayout.DefaultSize });
            var window = Window(popup);
            try
            {
                using (var ui = new FakeUi())
                {
                    PopupDraw(window)(ui.Draw, 16);
                    var call = Assert.Single(ui.IntSliders);
                    Assert.Equal("##size", call.Id);
                    Assert.Equal(PopupLayout.DefaultSize, call.Value);
                    Assert.Equal(PopupLayout.MinSize, call.Min);
                    Assert.Equal(PopupLayout.MaxSize, call.Max);
                }

                // A +10 slider step (e.g. Shift+Right / gamepad fast tweak) moves 100 % -> 110 %, never 100 % -> 150 %.
                using (var ui = new FakeUi())
                {
                    ui.IntEdit = (id, value) => id == "##size" ? value + 10 : value;
                    PopupDraw(window)(ui.Draw, 16);
                    Assert.Equal(110, popup.Current.Size);
                }

                // Typing 100 in ImGui's Ctrl+Click / Tab numeric edit gives 100 %, never 100 * 5 -> clamped to 200 %.
                using (var ui = new FakeUi(withLayout: true) { UnclampedInput = true })
                {
                    ui.IntEdit = (id, value) => id == "##size" ? 100 : value;
                    PopupDraw(window)(ui.Draw, 16);
                    Assert.Equal(100, popup.Current.Size);
                    Assert.Contains("100 %", ui.WindowTexts);
                }

                // Out-of-range Ctrl+Click numeric entry (ImGui TempInputScalar is unclamped by default) clamps to 50-200 %.
                using (var ui = new FakeUi(withLayout: true) { UnclampedInput = true })
                {
                    ui.IntEdit = (id, value) => id == "##size" ? 300 : value;
                    PopupDraw(window)(ui.Draw, 16);
                    Assert.Equal(PopupLayout.MaxSize, popup.Current.Size);
                    Assert.Contains("200 %", ui.WindowTexts);
                }

                // Below-minimum Ctrl+Click numeric entry clamps to 50 % and draws 50 % on the same frame.
                using (var ui = new FakeUi(withLayout: true) { UnclampedInput = true })
                {
                    ui.IntEdit = (id, value) => id == "##size" ? 10 : value;
                    PopupDraw(window)(ui.Draw, 16);
                    Assert.Equal(PopupLayout.MinSize, popup.Current.Size);
                    Assert.Contains("50 %", ui.WindowTexts);
                }

                // Out-of-range Ctrl+Click numeric entry on offset sliders clamps to 0-50 % and draws the clamped value.
                using (var ui = new FakeUi(withLayout: true) { UnclampedInput = true })
                {
                    ui.FloatEdit = (id, value) => id switch { "##offsetX" => 80f, "##offsetY" => -5f, _ => value };
                    PopupDraw(window)(ui.Draw, 16);
                    Assert.Equal(PopupLayout.MaxOffset, popup.Current.OffsetX);
                    Assert.Equal(0f, popup.Current.OffsetY);
                    Assert.Contains("50 %", ui.WindowTexts);
                    Assert.Contains("0 %", ui.WindowTexts);
                }
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Fact]
    public void Moving_offset_sliders_keeps_a_non_multiple_of_five_note_size()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, a => { a(); return true; }, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft, Size = 103 });
            var window = Window(popup);
            try
            {
                using var ui = new FakeUi();
                ui.FloatEdit = (id, value) => id switch { "##offsetX" => 12.5f, "##offsetY" => 7.2f, _ => value };
                PopupDraw(window)(ui.Draw, 16);
                Assert.Equal(12.5f, popup.Current.OffsetX);
                Assert.Equal(7.2f, popup.Current.OffsetY);
                Assert.Equal(103, popup.Current.Size);
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Fact]
    public void Reopening_the_window_after_closing_it_with_X_does_not_commit_a_discarded_popup_edit()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var open = true;
            var popup = new SkippedPopup(() => open, a => { a(); return true; }, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft, Size = 100 });
            var window = Window(popup);
            try
            {
                using (var ui = new FakeUi())
                {
                    ui.IntEdit = (id, value) => id == "##size" ? 150 : value;
                    PopupDraw(window)(ui.Draw, 16);
                }
                Assert.Equal(150, popup.Current.Size);
                Assert.Equal(100, popup.Saved.Size);

                // Closing via the window's title-bar X does not call SettingsWindow.Close(); SkippedPopup discards _preview.
                open = false;
                using (var ui = new FakeUi())
                    typeof(SkippedPopup).GetMethod("DrawNow", Private)!.CreateDelegate<Action<UiDraw>>(popup)(ui.Draw);
                Assert.Equal(100, popup.Current.Size);
                Assert.Equal(100, popup.Saved.Size);

                // Reopening F8 later must not resurrect and save that discarded 150 % edit.
                window.Open();
                Assert.Equal(100, popup.Saved.Size);
                Assert.Equal(100, popup.Current.Size);
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Fact]
    public void Disposing_or_closing_after_X_close_does_not_resurrect_a_discarded_popup_edit()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var open = true;
            var popup = new SkippedPopup(() => open, a => { a(); return true; }, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft, Size = 100 });
            var window = Window(popup);
            try
            {
                using (var ui = new FakeUi())
                {
                    ui.IntEdit = (id, value) => id == "##size" ? 150 : value;
                    PopupDraw(window)(ui.Draw, 16);
                }
                Assert.Equal(150, popup.Current.Size);
                Assert.Equal(100, popup.Saved.Size);

                // Window closed via X -> SkippedPopup discards _preview.
                open = false;
                using (var ui = new FakeUi())
                    typeof(SkippedPopup).GetMethod("DrawNow", Private)!.CreateDelegate<Action<UiDraw>>(popup)(ui.Draw);

                // Mod unload / quit (Dispose -> Close) or Close while closed must NOT commit the discarded _popupEdit.
                window.Close();
                window.Dispose();
                Assert.Equal(100, popup.Saved.Size);
                Assert.Equal(100, popup.Current.Size);
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Fact]
    public void Reopening_before_DrawNow_runs_still_discards_stale_preview_and_moving()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, a => { a(); return true; }, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft, Size = 100 });
            var window = Window(popup);
            try
            {
                using (var ui = new FakeUi())
                {
                    ui.IntEdit = (id, value) => id == "##size" ? 150 : value;
                    PopupDraw(window)(ui.Draw, 16);
                }
                popup.SetMoving(true);
                Assert.Equal(150, popup.Current.Size);
                Assert.True(popup.Moving);

                // Even if DrawNow has not run yet with !open, Open() starts clean without stale preview or Move on screen.
                window.Open();
                Assert.Equal(100, popup.Current.Size);
                Assert.Equal(100, popup.Saved.Size);
                Assert.False(popup.Moving);
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Fact]
    public void Cancelling_move_on_screen_mid_drag_discards_the_uncommitted_drag_preview()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, a => { a(); return true; }, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft, OffsetX = 5, OffsetY = 5, Size = 115 });
            try
            {
                popup.SetMoving(true);
                popup.Preview(new PopupSettings { Corner = PopupCorner.BottomRight, OffsetX = 25, OffsetY = 25, Size = 115 });
                typeof(SkippedPopup).GetField("_drag", Private)!.SetValue(popup, (1f, 1f, 228f, 28f));

                // Done moving pressed (e.g. keyboard Enter/Space) before releasing the mouse drag: discard the preview.
                popup.SetMoving(false);
                Assert.False(popup.Moving);
                Assert.True(popup.Current.SameAs(popup.Saved));
                Assert.Equal(PopupCorner.TopLeft, popup.Current.Corner);
            }
            finally { popup.Stop(); }
        });
    }

    [Fact]
    public void Reset_position_preserves_a_size_edit_submitted_on_the_same_frame()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, a => { a(); return true; }, () => "sample");
            popup.Start();
            popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft, OffsetX = 10, Size = 100 });
            var window = Window(popup);
            try
            {
                using var ui = new FakeUi(withLayout: true);
                ui.IntEdit = (id, value) => id == "##size" ? 150 : value;
                ui.SliderDeactivated = id => id == "##size";
                ui.ButtonClick = id => id.Contains("###popupReset", StringComparison.Ordinal);
                PopupDraw(window)(ui.Draw, 16);

                Assert.Equal(PopupCorner.Default, popup.Saved.Corner);
                Assert.Equal(150, popup.Saved.Size);
            }
            finally { window.Dispose(); popup.Stop(); }
        });
    }

    [Fact]
    public void Popup_sliders_mute_size_grab_when_disabled_and_draw_the_updated_value_on_the_same_frame()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var popup = new SkippedPopup(() => true, a => { a(); return true; }, () => "sample");
            popup.Start();
            var window = Window(popup);
            try
            {
                // At Kiln's default place (!own), all three sliders are greyed out including the size slider's grab handle,
                // and edits to disabled sliders are dropped without changing saved/current values or centered labels.
                using (var ui = new FakeUi(withLayout: true))
                {
                    ui.FloatEdit = (id, value) => id is "##offsetX" or "##offsetY" ? 25f : value;
                    ui.IntEdit = (id, value) => id == "##size" ? 150 : value;
                    PopupDraw(window)(ui.Draw, 16);
                    Assert.Contains("##offsetX", ui.MutedGrabSliders);
                    Assert.Contains("##offsetY", ui.MutedGrabSliders);
                    Assert.Contains("##size", ui.MutedGrabSliders);
                    Assert.Equal(0, ui.ColorStackDepth);
                    Assert.Equal(PopupCorner.Default, popup.Current.Corner);
                    Assert.Equal(0f, popup.Current.OffsetX);
                    Assert.Equal(0f, popup.Current.OffsetY);
                    Assert.Equal(100, popup.Current.Size);
                    Assert.Equal(new[] { "0 %", "0 %", "100 %" }, ui.WindowTexts);
                }

                // When dragged in a corner, grab handles are not muted and each slider's centered label reflects the updated value on the same frame.
                popup.SaveNow(new PopupSettings { Corner = PopupCorner.TopLeft, OffsetX = 0, OffsetY = 0, Size = 100 });
                using (var ui = new FakeUi(withLayout: true))
                {
                    ui.FloatEdit = (id, value) => id switch { "##offsetX" => 12.5f, "##offsetY" => 7.5f, _ => value };
                    ui.IntEdit = (id, value) => id == "##size" ? 150 : value;
                    PopupDraw(window)(ui.Draw, 16);
                    Assert.Empty(ui.MutedGrabSliders);
                    Assert.Equal(0, ui.ColorStackDepth);
                    Assert.Contains("12.5 %", ui.WindowTexts);
                    Assert.Contains("7.5 %", ui.WindowTexts);
                    Assert.Contains("150 %", ui.WindowTexts);
                }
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
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SingleFloat(float x);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void VoidPtr(nint ptr);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PushColorFn(uint slot, uint color);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PushVarFn(uint slot, float x, float y);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PopCount(uint count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DrawRectInFn(uint layer, float x0, float y0, float x1, float y1, uint color, float rounding, float thickness);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DrawTextInFn(uint layer, float x, float y, uint color, float size, float wrap, Text text);
        private readonly List<Delegate> _callbacks = [];
        private readonly FieldInfo _field;
        private readonly object? _previous;
        private readonly nint _table;
        private readonly Type _type;
        private readonly FieldInfo? _field3;
        private readonly object? _previous3;
        private readonly nint _table3;
        public readonly UiDraw Draw = (UiDraw)Activator.CreateInstance(typeof(UiDraw), nonPublic: true)!;
        public Func<string, float, float>? FloatEdit;
        public Func<string, int, int>? IntEdit;
        public Func<string, bool>? ButtonClick;
        public Func<string, bool>? SliderDeactivated;
        public bool UnclampedInput;
        public int SliderCalls, Rectangles;
        public float ContentWidth, ContentFont;
        public (float X, float Y) ContentPadding;
        public int VarDepth;
        private float _fontUnits;
        public bool HeaderOpen = true, TabsOpen = true;
        public readonly List<(string Id, int Value, int Min, int Max)> IntSliders = [];
        public readonly List<string> MutedGrabSliders = [];
        public readonly List<string> WindowTexts = [];
        public readonly List<(float Top, float Height)> PreviewRects = [];
        public int ColorStackDepth => _colorSlots.Count;
        private readonly Stack<uint> _colorSlots = new();
        private string? _lastItemId;
        // With a LookModel (below) the fake also keeps what was drawn, in order, and answers sizes and scales like Kiln does.
        public readonly List<(float X, float Y, string Text, float Size)> Texts = [];
        public readonly List<(float X0, float Y0, float X1, float Y1, float Rounding)> Rects = [];
        private readonly Stack<UiStyle> _looks = new();
        public int LooksOn => _looks.Count;
        private bool InGameLook => _looks.TryPeek(out var look) && look != UiStyle.Kiln;
        private readonly LookModel? _model;
        private float Scale => (InGameLook ? _model?.GameScale : _model?.ClassicScale) ?? 1f;
        private float FontPixels => (_fontUnits > 0 ? _fontUnits : InGameLook ? 21f : 16f) * Scale;
        private readonly nint _chromeTable;
        private readonly Type? _chrome;

        public unsafe FakeUi(LookModel? model = null, bool withLayout = false)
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
            Put("Button", new Button((text, _, _) =>
            {
                var id = text.ToString();
                _lastItemId = id;
                return (ButtonClick?.Invoke(id) ?? false) ? (byte)1 : (byte)0;
            }));
            Put("SmallButton", new Small(text =>
            {
                _lastItemId = text.ToString();
                return 0;
            }));
            Put("CollapsingHeader", new Header((_, _) => HeaderOpen ? (byte)1 : (byte)0));
            Put("SliderFloat", new FloatSlider((Text text, ref float value, float min, float max) =>
            {
                SliderCalls++;
                var id = text.ToString();
                _lastItemId = id;
                if (_colorSlots.Contains((uint)UiColorSlot.SliderGrab)) MutedGrabSliders.Add(id);
                var edited = FloatEdit?.Invoke(id, value) ?? value;
                var next = UnclampedInput ? edited : Math.Clamp(edited, min, max);
                var changed = next != value;
                value = next;
                return changed ? (byte)1 : (byte)0;
            }));
            Put("SliderInt", new IntSlider((Text text, ref int value, int min, int max) =>
            {
                SliderCalls++;
                var id = text.ToString();
                _lastItemId = id;
                IntSliders.Add((id, value, min, max));
                if (_colorSlots.Contains((uint)UiColorSlot.SliderGrab)) MutedGrabSliders.Add(id);
                var edited = IntEdit?.Invoke(id, value) ?? value;
                var next = UnclampedInput ? edited : Math.Clamp(edited, min, max);
                var changed = next != value;
                value = next;
                return changed ? (byte)1 : (byte)0;
            }));
            Put("SameLine", new Pair((_, _) => { }));
            Put("Dummy", new Pair((w, h) =>
            {
                if (h != 0 || model is null) return;
                ContentWidth = w;
                ContentFont = FontPixels;
            }));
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
            if (withLayout)
            {
                Marshal.WriteInt32(_table, length);
                var type3 = native.GetNestedType("Table3", BindingFlags.Public)!;
                _field3 = native.GetField("_table3", BindingFlags.Static | BindingFlags.NonPublic)!;
                _previous3 = _field3.GetValue(null);
                var length3 = Marshal.SizeOf(type3);
                _table3 = Marshal.AllocHGlobal(length3);
                Marshal.Copy(new byte[length3], 0, _table3, length3);
                foreach (var field in type3.GetFields().Where(f => f.FieldType.IsFunctionPointer))
                    Put3(type3, field.Name, new BoolQuery(() => 0));
                Put3(type3, "SetNextItemWidth", new SingleFloat(_ => { }));
                Put3(type3, "PushFontSize", new SingleFloat(size => _fontUnits = size));
                Put3(type3, "PopFontSize", new Nothing(() => _fontUnits = 0));
                Put3(type3, "PushVar", new PushVarFn((slot, x, y) =>
                {
                    VarDepth++;
                    if (slot == (uint)UiStyleVar.FramePadding) ContentPadding = (x, y);
                }));
                Put3(type3, "PopVar", new PopCount(count => VarDepth -= (int)count));
                var fontOffset = (int)Marshal.OffsetOf(native.GetNestedType("Cursor")!, "FontSize");
                Put3(type3, "GetCursor", new VoidPtr(ptr =>
                {
                    if (model is not null) Marshal.WriteInt32(ptr + fontOffset, BitConverter.SingleToInt32Bits(FontPixels));
                }));
                Put3(type3, "SetCursorPos", new Pair((_, _) => { }));
                var itemType = native.GetNestedType("Item", BindingFlags.Public)!;
                var deactivatedOffset = (int)Marshal.OffsetOf(itemType, "Deactivated");
                Put3(type3, "GetItem", new VoidPtr(ptr =>
                {
                    if (_lastItemId is { } id && (SliderDeactivated?.Invoke(id) ?? false))
                        Marshal.WriteByte(ptr + deactivatedOffset, 1);
                }));
                Put3(type3, "DrawRectIn", new DrawRectInFn((_, _, top, _, bottom, _, _, _) =>
                {
                    if (top > 0) PreviewRects.Add((top, bottom - top));
                }));
                Put3(type3, "DrawTextIn", new DrawTextInFn((_, _, _, _, _, _, text) =>
                {
                    if (_colorSlots.Contains((uint)UiColorSlot.Text))
                        throw new InvalidOperationException("UiColorSlot.Text stayed pushed into DrawTextIn");
                    WindowTexts.Add(text.ToString());
                }));
                Put3(type3, "PushColor", new PushColorFn((slot, _) => _colorSlots.Push(slot)));
                Put3(type3, "PopColor", new PopCount(count =>
                {
                    for (var i = 0; i < count && _colorSlots.Count > 0; i++) _colorSlots.Pop();
                }));
                _field3.SetValue(null, Pointer.Box((void*)_table3, _field3.FieldType));
            }
            if (model is not null)
            {
                // The player uses the game look. The ember look and Ui.Frame use the display scale.
                Marshal.WriteInt32(_table, length);   // the whole table is there (UiNative.HasGameUi), so Look pushes
                Put("PushStyle", new PushStyle(style => _looks.Push((UiStyle)style)));
                Put("PopStyle", new Nothing(() => _looks.Pop()));
                Put("TextSize", new TextSize((Text text, float size, ref float width, ref float height) =>
                {
                    var px = size > 0 ? size : FontPixels;
                    width = 0.5f * px * text.Length;   // every glyph half an em wide
                    height = px;
                }));
                Put("DrawRect", new Rect((x0, y0, x1, y1, _, rounding, _) =>
                {
                    Rectangles++;
                    Rects.Add((x0, y0, x1, y1, rounding));
                }));
                Put("DrawText", new DrawText((x, y, _, size, text) =>
                    Texts.Add((x, y, text.ToString(), size > 0 ? size : FontPixels))));
                _chrome = typeof(UiDraw).Assembly.GetType("Kiln.ChromeNative")!;
                var chromeType = _chrome.GetNestedType("Table", BindingFlags.Public)!;
                var chromeLength = Marshal.SizeOf(chromeType);
                _chromeTable = Marshal.AllocHGlobal(chromeLength);
                Marshal.Copy(new byte[chromeLength], 0, _chromeTable, chromeLength);
                Marshal.WriteInt32(_chromeTable, chromeLength);
                var scaleHere = new ScaleHere(() => Scale);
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

        private void Put3(Type type3, string name, Delegate callback)
        {
            _callbacks.Add(callback);
            Marshal.WriteIntPtr(_table3 + (int)Marshal.OffsetOf(type3, name), Marshal.GetFunctionPointerForDelegate(callback));
        }

        public void Dispose()
        {
            _field.SetValue(null, _previous);
            if (_field3 is not null)
            {
                _field3.SetValue(null, _previous3);
                Marshal.FreeHGlobal(_table3);
            }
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
    private sealed record LookModel(float ClassicScale, float GameScale);
}
