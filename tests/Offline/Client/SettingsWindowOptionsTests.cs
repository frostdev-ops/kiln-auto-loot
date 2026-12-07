// SPDX-License-Identifier: MIT
// The F8 window's options. The window is laid out from the font's size (Space(fs * 30f, ...)), so the look it is drawn in
// decides its size: Kiln draws the window of a mod made for mod API 0.2.35 or later in the game look (21 units per em at the
// game's UI scale), and 0.2.31, built for API 0.2.48, came out about twice its old size. ClassicLook keeps the look and size
// it had up to 0.2.30.
using Kiln;
using KilnAutoLoot.Client;

namespace KilnAutoLoot.Offline;

public sealed class SettingsWindowOptionsTests
{
    [Fact]
    public void The_window_is_drawn_in_the_classic_look_so_it_keeps_the_size_it_had_before_0_2_31()
    {
        var options = SettingsWindow.WindowOptions();
#pragma warning disable KILNX033 // the redesign's option: this window stays as it was
        Assert.True(options.ClassicLook);
#pragma warning restore KILNX033
    }

    [Fact]
    public void The_window_still_opens_on_request_fits_its_content_and_opens_in_the_middle()
    {
        var options = SettingsWindow.WindowOptions();
        Assert.False(options.StartOpen);   // F8 opens it
        Assert.True(options.AutoResize);
        Assert.Equal((0.5f, 0.5f), options.Position);
        Assert.Null(options.Theme);   // the player's look, as before: ClassicLook is ignored with a theme or UiStyle.Kiln
        Assert.Equal(UiStyle.Player, options.Style);
    }
}
