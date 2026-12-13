// SPDX-License-Identifier: MIT
// F8 follows the player's Kiln look. PopupUiTests checks the layout at different window scales.
using Kiln;
using KilnAutoLoot.Client;

namespace KilnAutoLoot.Offline;

public sealed class SettingsWindowOptionsTests
{
    [Fact]
    public void F8_allows_Kiln_to_match_the_games_UI_scale()
    {
        var options = SettingsWindow.WindowOptions();
#pragma warning disable KILNX033 // the classic look would lock the window to display DPI
        Assert.False(options.ClassicLook);
#pragma warning restore KILNX033
    }

    [Fact]
    public void The_window_still_opens_on_request_fits_its_content_and_opens_in_the_middle()
    {
        var options = SettingsWindow.WindowOptions();
        Assert.False(options.StartOpen);   // F8 opens it
        Assert.True(options.AutoResize);
        Assert.Equal((0.5f, 0.5f), options.Position);
        Assert.Null(options.Theme);
        Assert.Equal(UiStyle.Player, options.Style);
    }
}
