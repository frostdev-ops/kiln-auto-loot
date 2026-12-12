// SPDX-License-Identifier: MIT
// A guard for the F8 window's buttons (HTR's report: a picker button's text was hard to read): the text of a button reads
// at WCAG's 4.5:1 or better on its fill, in every look the window can be drawn in. The window draws in Kiln's classic game
// look (WindowOptions.ClassicLook), so a plain button is what kiln.ui makes of the palette (native/services/ui/style.cpp
// apply_roles: Button role at 85 %, hovered = Header role at 90 %, held = Accent role at 85 %, text = Text role) and, in
// Kiln's own ember look, make_kiln's fixed colours. A chosen picker button is drawn by SettingsWindow.Choice: the accent in
// all three states, with SettingsWindow.ChosenText. A plain button's hovered and held fills are kiln.ui's own (the game look's
// held accent fill carries the look's text at 1.8:1, ember's hovered and held fills at 3.2:1 and 2.5:1), so those are not
// asserted here.
using System.Reflection;
using System.Text.RegularExpressions;
using Kiln;
using KilnAutoLoot.Client;

namespace KilnAutoLoot.Offline;

public sealed class ButtonContrastTests
{
    private const double Min = 4.5;

    /// <summary>A look's palette as the mod sees it (ui.Palette) and the colours kiln.ui draws a plain button with.</summary>
    public sealed record Look(string Name, Color Text, Color Accent, Color Window,
        (Color Fill, float Alpha) Rest, (Color Fill, float Alpha) Hover, (Color Fill, float Alpha) Held)
    {
        public override string ToString() => Name;

        /// <summary>The three states of a plain button over the window: fill at its alpha over the window's colour.</summary>
        public IEnumerable<(string State, Color Fill)> Plain()
        {
            yield return ("rest", Over(Rest));
            yield return ("hovered", Over(Hover));
            yield return ("held", Over(Held));
        }

        private Color Over((Color Fill, float Alpha) f) => new(
            (byte)Math.Round(f.Fill.R * f.Alpha + Window.R * (1 - f.Alpha)),
            (byte)Math.Round(f.Fill.G * f.Alpha + Window.G * (1 - f.Alpha)),
            (byte)Math.Round(f.Fill.B * f.Alpha + Window.B * (1 - f.Alpha)));
    }

    // The game look with the game's own colours (docs/re/game-ui.md: tile #363246, outline #f5c558, row highlight #896828;
    // the label is white, made a touch warm to #eeeae2), the neutral stand-in used until they are read, Kiln's own look.
    private static readonly Look Game = FromRoles("game look (game colours)",
        text: new(0xee, 0xea, 0xe2), button: new(0x36, 0x32, 0x46), header: new(0x89, 0x68, 0x28), accent: new(0xf5, 0xc5, 0x58),
        window: new(26, 24, 34));
    private static readonly Look Neutral = FromRoles("game look (neutral stand-in)",
        text: new(0xeb, 0xe8, 0xe3), button: new(0x39, 0x38, 0x41), header: new(0x6e, 0x5f, 0x3c), accent: new(0xdc, 0xc2, 0x7a),
        window: new(0x1c, 0x1c, 0x21));
    private static readonly Look Ember = new("Kiln's ember look",
        Text: new(0xf4, 0xec, 0xe6), Accent: new(0xff, 0x6a, 0x1a), Window: new(0x0f, 0x0d, 0x0c),
        Rest: (new(0xb8, 0x3f, 0x05), 0.85f), Hover: (new(0xe5, 0x53, 0x0a), 1f), Held: (new(0xff, 0x6a, 0x1a), 1f));

    private static Look FromRoles(string name, Color text, Color button, Color header, Color accent, Color window) =>
        new(name, text, accent, window, (button, 0.85f), (header, 0.90f), (accent, 0.85f));

    public static TheoryData<Look> Looks => new() { Game, Neutral, Ember };

    [Theory]
    [MemberData(nameof(Looks))]
    public void A_chosen_picker_button_reads_in_every_look(Look look)
    {
        // Choice: the accent in every state, text by ChosenText
        var text = SettingsWindow.ChosenText(look.Accent, look.Text);
        var ratio = SettingsWindow.Contrast(look.Accent, text);
        Assert.True(ratio >= Min, $"{look}: chosen button {ratio:0.00}:1");
    }

    [Theory]
    [MemberData(nameof(Looks))]
    public void A_plain_buttons_text_reads_at_rest_in_every_look(Look look)
    {
        var (_, fill) = look.Plain().First();
        var ratio = SettingsWindow.Contrast(fill, look.Text);
        Assert.True(ratio >= Min, $"{look}: rest {ratio:0.00}:1");
    }

    /// <summary>The colours the mod writes its notes in, drawn on the window (as written in ProfileBar, SalvagePanel,
    /// IgnoreEditor, CarryLimitEditor, SettingsWindow; Every_note_colour_the_client_writes_with_is_in_the_check keeps the
    /// list whole). They are never put on a button's fill: the "Delete?" and "Clear
    /// all?" confirm buttons once were (orange and red text, 1.1:1 to 4.3:1 on the look's hovered, held and ember fills)
    /// and keep the look's own button text now.</summary>
    private static readonly (string Name, Color Value)[] Notes =
    [
        ("Orange", new Color(255, 166, 77)),
        ("OnGreen / Green", new Color(140, 220, 150)),
        ("MarkedRed", new Color(235, 95, 85)),
        ("UnknownRed", new Color(230, 115, 89)),
        ("Muted", new Color(160, 160, 160)),
        ("HintGrey", new Color(150, 150, 150)),
        ("ValueText", new Color(242, 235, 224)),
    ];

    public static TheoryData<string, Color> NoteColours
    {
        get
        {
            var data = new TheoryData<string, Color>();
            foreach (var (name, value) in Notes) data.Add(name, value);
            return data;
        }
    }

    /// <summary>Colours in the client that are not text on the window: Clear hides a slider's own number (the mod draws
    /// it), ChosenInk is a chosen button's ink (A_chosen_picker_button_reads_in_every_look), BeyondHit is a see-through
    /// line in the world (the sight rays).</summary>
    private static readonly HashSet<string> NotNoteColours = ["Clear", "ChosenInk", "BeyondHit"];

    [Fact]
    public void Every_note_colour_the_client_writes_with_is_in_the_check()
    {
        var checkedColours = Notes.Select(n => n.Value).ToHashSet();
        var missing = typeof(SettingsWindow).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(SettingsWindow).Namespace)
            .SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(f => f.IsInitOnly && f.FieldType == typeof(Color) && !NotNoteColours.Contains(f.Name))
                .Select(f => (Name: t.Name + "." + f.Name, Value: (Color)f.GetValue(null)!)))
            .Where(c => !checkedColours.Contains(c.Value))
            .Select(c => c.Name)
            .ToList();
        Assert.True(missing.Count == 0, "add to NoteColours (or NotNoteColours): " + string.Join(", ", missing));
    }

    private static string Root
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(dir, "KilnAutoLoot.csproj"))) dir = Path.GetDirectoryName(dir)!;
            return dir;
        }
    }

    private static bool IsPushLine(string line)
    {
        var t = line.Trim();
        return t.StartsWith("using (", StringComparison.Ordinal) && t.Contains("PushColor(", StringComparison.Ordinal) && !t.EndsWith(';');
    }

    /// <summary>The statement a chain of using lines ending at <paramref name="last"/> guards: a block up to its closing
    /// brace, else the lines up to the first one ending in ';'.</summary>
    private static string Guarded(string[] lines, int last)
    {
        var body = new List<string>();
        var i = last + 1;
        if (i < lines.Length && lines[i].Trim().StartsWith('{'))
        {
            var depth = 0;
            for (; i < lines.Length; i++)
            {
                body.Add(lines[i]);
                depth += lines[i].Count(c => c == '{') - lines[i].Count(c => c == '}');
                if (depth <= 0) break;
            }
        }
        else
            for (; i < lines.Length; i++)
            {
                body.Add(lines[i]);
                if (lines[i].TrimEnd().EndsWith(';')) break;
            }
        return string.Join("\n", body);
    }

    /// <summary>Lines (1-based) where a text colour is pushed around a button without that button's own fills being pushed
    /// with it: the note colours read at 1.1:1 to 4.3:1 on the look's button fills (the 0.2.35 "Delete?" and "Clear all?").</summary>
    internal static List<int> TextOnButton(string[] lines)
    {
        var found = new List<int>();
        var button = new Regex(@"\b(Small)?Button\(");
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains("PushColor(UiColorSlot.Text,", StringComparison.Ordinal)) continue;
            var t = lines[i].Trim();
            if (t.StartsWith("using (", StringComparison.Ordinal) && t.EndsWith(';'))
            {
                // one line: using (ui.PushColor(UiColorSlot.Text, x)) statement;
                if (button.IsMatch(t)) found.Add(i + 1);
                continue;
            }
            var start = i;
            while (start > 0 && IsPushLine(lines[start - 1])) start--;
            var end = i;
            while (end + 1 < lines.Length && IsPushLine(lines[end + 1])) end++;
            var chain = string.Join("\n", lines[start..(end + 1)]);
            if (button.IsMatch(Guarded(lines, end)) && !chain.Contains("UiColorSlot.Button,", StringComparison.Ordinal)) found.Add(i + 1);
            i = end;
        }
        return found;
    }

    [Fact]
    public void No_note_colour_is_pushed_onto_a_buttons_text()
    {
        var failures = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => TextOnButton(File.ReadAllLines(f)).Select(n => Path.GetFileName(f) + ":" + n))
            .ToList();
        Assert.True(failures.Count == 0, "text colour on a button without its fills: " + string.Join(", ", failures));
    }

    [Fact]
    public void The_button_guard_finds_0_2_35s_confirm_buttons_and_passes_a_chosen_button()
    {
        string[] old =
        [
            "            using (ui.PushColor(UiColorSlot.Text, Orange))",
            "                if (ui.SmallButton(T(\"profileDeleteSure\") + \"###delete\"))",
            "                {",
            "                    link.DeleteProfile(active.Id);",
            "                }",
        ];
        Assert.Equal(new[] { 1 }, TextOnButton(old));
        string[] chosen =
        [
            "        using (ui.PushColor(UiColorSlot.Button, accent))",
            "        using (ui.PushColor(UiColorSlot.ButtonHovered, accent))",
            "        using (ui.PushColor(UiColorSlot.Text, ChosenText(accent, p.Text)))",
            "            pressed = ui.Button(label);",
        ];
        Assert.Empty(TextOnButton(chosen));
        Assert.Empty(TextOnButton(["        using (ui.PushColor(UiColorSlot.Text, Clear)) changed = ui.Slider(\"##s\", ref v, 0, 1);"]));
    }

    [Theory]
    [MemberData(nameof(NoteColours))]
    public void A_note_colour_reads_on_the_window_of_every_look(string name, Color note)
    {
        var failures = new List<string>();
        foreach (var look in new[] { Game, Neutral, Ember })
        {
            var ratio = SettingsWindow.Contrast(look.Window, note);
            if (ratio < Min) failures.Add($"{look}: {ratio:0.00}:1");
        }
        Assert.True(failures.Count == 0, name + ": " + string.Join("; ", failures));
    }
}
