// SPDX-License-Identifier: MIT
// 0.2.26 (HadToRegister): the chosen button of the F8 window's pickers ("Trees with skipped items", the Skipped note's
// spot) showed the look's light text on the look's gold accent and could not be read. Its text is now whichever of a
// dark ink and the look's text reads better on the accent.
using Kiln;
using KilnAutoLoot.Client;

namespace KilnAutoLoot.Offline;

public sealed class ChosenButtonTests
{
    // Kiln's own looks (native/services/ui/look_palette.h): the neutral stand-in of the game look and the ember look
    private static readonly Color NeutralAccent = new(0xdc, 0xc2, 0x7a), NeutralText = new(0xeb, 0xe8, 0xe3);
    private static readonly Color EmberAccent = new(0xff, 0x6a, 0x1a), EmberText = new(0xf4, 0xec, 0xe6);
    // a bright yellow-gold like the game look's highlight, with the game's near-white label text
    private static readonly Color GameGold = new(0xf0, 0xc8, 0x50), GameText = new(0xee, 0xea, 0xe2);

    public static TheoryData<Color, Color> LightAccents => new()
    {
        { NeutralAccent, NeutralText },
        { EmberAccent, EmberText },
        { GameGold, GameText },
        { new Color(255, 255, 0), new Color(255, 255, 255) },
    };

    [Theory]
    [MemberData(nameof(LightAccents))]
    public void A_light_accent_gets_dark_text_that_reads_well(Color accent, Color text)
    {
        Assert.True(SettingsWindow.Contrast(accent, text) < 3, "the look's own text was hard to read on it");
        var chosen = SettingsWindow.ChosenText(accent, text);
        Assert.Equal(SettingsWindow.ChosenInk, chosen);
        Assert.True(SettingsWindow.Contrast(accent, chosen) >= 4.5, $"contrast {SettingsWindow.Contrast(accent, chosen):0.00}");
    }

    [Fact]
    public void A_dark_accent_keeps_the_looks_light_text()
    {
        var blue = new Color(40, 60, 120);
        var text = new Color(235, 232, 227);
        Assert.Equal(text, SettingsWindow.ChosenText(blue, text));
        Assert.True(SettingsWindow.Contrast(blue, text) > SettingsWindow.Contrast(blue, SettingsWindow.ChosenInk));
    }

    [Fact]
    public void The_ink_is_dark_and_contrast_is_wcags_ratio()
    {
        Assert.Equal(21, SettingsWindow.Contrast(new Color(0, 0, 0), new Color(255, 255, 255)), 3);
        Assert.Equal(1, SettingsWindow.Contrast(NeutralAccent, NeutralAccent), 6);
        Assert.Equal(SettingsWindow.Contrast(GameGold, GameText), SettingsWindow.Contrast(GameText, GameGold), 9);
        Assert.True(SettingsWindow.Contrast(SettingsWindow.ChosenInk, new Color(0, 0, 0)) < 1.2);   // close to black
        // alpha does not count: the accent's colour decides
        Assert.Equal(SettingsWindow.ChosenText(NeutralAccent, NeutralText),
            SettingsWindow.ChosenText(NeutralAccent.WithAlpha(128), NeutralText));
    }
}
