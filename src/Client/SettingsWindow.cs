// SPDX-License-Identifier: MIT
// The F8 window: the profile bar (ProfileBar), a status line (auto loot, gather focus), then one tab per page (Looting,
// Containers, Smashing, Filters, Where & bag, Ranges, World), then the footer, the restart note (only `enabled`) and
// the close button. Widgets: checkboxes, meter, seconds and count sliders, choice combos, picker buttons (one per
// option, the chosen one in the accent colour: "Trees with skipped items", 0.2.25; since 0.2.26 with dark text on a
// light accent), the stack size slider and number field, the skip-list and only-list editors (the list that does not
// decide is folded away), the carry-limits editor; tooltips are the help texts. Personal settings are this game's; the
// World page is editable when this game hosts and read-only (from the server's answer) when joined. Under a personal
// setting the server applies differently, it says what the server uses. While "Loot corpses only" is on, the settings
// it decides (SettingCatalog.CorpsesOnlyDecides) are greyed out under a short note, showing the player's own values,
// which stay saved and cannot be changed until it is off again. Under "Note when something is skipped", folded away:
// where the Skipped note shows and how big (0.2.23, SkippedPopup).
// Render thread (Draw); Open/Close from the key handlers (main thread).
using System.Globalization;
using Kiln;
using KilnAutoLoot.Core;
using Texts = KilnAutoLoot.Core.Texts;
using KClient = Kiln.Client;

namespace KilnAutoLoot.Client;

/// <summary>The mod's keys as bound now, for the window's texts; Fixed = all four (a profile key may not be one).</summary>
internal sealed record WindowKeys(Func<string> Menu, Func<string> Toggle, Func<string> NextProfile, Func<string> Focus,
    Func<IEnumerable<string>> Fixed);

internal sealed class SettingsWindow(Data data, SettingsLink link, WindowKeys keys, FocusNotes focus,
    Action<Net.CommandKind> command, SalvagePanel salvage, SightRayOverlay sightRays, SkippedPopup popup)
{
    private static readonly Color Orange = new(255, 166, 77);
    private static readonly Color OnGreen = new(140, 220, 150);
    private static readonly Color ValueText = new(242, 235, 224);
    private static readonly Color Clear = new(0, 0, 0, 0);
    internal static readonly Color UnknownRed = new(242, 132, 105);
    internal static readonly Color HintGrey = new(160, 160, 160);

    private readonly object _lock = new();
    private readonly IgnoreEditor _ignore = new(data.Items);
    private readonly IgnoreEditor _only = new(data.Items, ListTexts.Only);
    private readonly CarryLimitEditor _carry = new(data.Items);
    private readonly ProfileBar _profiles = new(link, keys);
    private UiWindow? _window;
    private bool _windowGerman;
    private bool _german;
    private PersonalSettings _edit = new();
    private volatile bool _reload;
    private bool _dragging;                 // a personal slider or the stack field is being edited
    private readonly Dictionary<string, float> _worldDrag = new();
    private int? _stackDrag;
    private string _stackText = "";
    private bool _stackTextActive;
    private PopupSettings? _popupEdit;      // a slider of the Skipped note's place is held: saved when let go
    private bool _popupDrawn;

    public bool IsOpen => _window?.Open ?? false;

    /// <summary>The personal settings changed elsewhere (F9, a file edit): take them at the next frame.</summary>
    public void Reload() => _reload = true;

    /// <summary>Let Kiln choose the player's look and follow their “Match the game's UI scale” setting.</summary>
    internal static UiWindowOptions WindowOptions() =>
        new() { StartOpen = false, AutoResize = true, Position = (0.5f, 0.5f) };

    public void Open()
    {
        var german = Texts.German(link.Personal.Language, GameLanguage.Current);
        lock (_lock)
        {
            if (_window is null || german != _windowGerman)
            {
                _window?.Dispose();
                _window = Ui.Window(string.Format(Texts.Get("title", german), AutoLootMod.Version), Draw, WindowOptions());
                _windowGerman = german;
            }
            _german = german;
            _edit = link.Personal.Clone();
            _reload = false;
            _dragging = false;
            _worldDrag.Clear();
            _stackDrag = null;
            _stackTextActive = false;
            _popupEdit = null;   // discard any edit left behind by an external/X close
            popup.DiscardPending();
            _ignore.Reset();
            _only.Reset();
            _carry.Reset();
            _profiles.Reset();
        }
        _window.Show();
    }

    public void Close()
    {
        lock (_lock)
        {
            CommitPopupEdit();
            popup.SetMoving(false);
            _window?.Hide();
        }
    }

    private void CommitPopupEdit()
    {
        if (_popupEdit is not { } edit) return;
        _popupEdit = null;
        if (popup.HasPreview) popup.Commit(edit);
    }

    /// <summary>Opens the window (if closed) for the Salvage tab's confirm of the marked gear.</summary>
    public void OpenSalvageConfirm()
    {
        salvage.ConfirmAsked = true;
        if (!IsOpen) Open();
    }

    public void Dispose()
    {
        Close();
        _window?.Dispose();
        _window = null;
    }

    private string T(string key) => Texts.Get(key, _german);

    private void Draw(UiDraw ui)
    {
        lock (_lock)
        {
            if (KeyActions.EscapeCloses(IsOpen) && ui.KeyPressed(UiKey.Escape))
            {
                Close();
                return;
            }
            if (_reload && !_dragging)
            {
                _reload = false;
                _edit = link.Personal.Clone();
            }
            DrawWindow(ui);
        }
    }

    private void DrawWindow(UiDraw ui)
    {
        // Keep the compact controls from 0.2.32. The game look's default 21-unit font made every
        // font-relative width grow in 0.2.31. FontSize takes UI units, padding takes pixels.
        const float textSize = 16f;
        var gameLook = Ui.Themes.Player.Look is UiLook.Game or UiLook.Translucent;
        var scale = ui.Scale;
        using var font = gameLook ? ui.FontSize(textSize) : default;
        using var padding = gameLook ? ui.PushVar(UiStyleVar.FramePadding, 10f * scale, 6f * scale) : default;

        // The sample is foreground drawing, not an ImGui widget. Do not leave editable controls underneath it.
        if (popup.Moving)
        {
            CommitPopupEdit();
            ui.TextWrapped(T("popupMoveHint"));
            if (ui.Button(T("popupMoveDone") + "###popupMoveDone")) popup.SetMoving(false);
            return;
        }
        _popupDrawn = false;
        var cursor = ui.HasLayout ? ui.Cursor : default;
        var fs = cursor.FontSize > 0 ? cursor.FontSize : textSize * scale;
        var line = cursor.LineHeight > 0 ? cursor.LineHeight + fs * 0.45f : fs * 1.45f;
        var restartPending = false;
        var effective = link.Effective(_edit);

        ui.Space(fs * 30f, 0);   // one width for every page, so the window does not jump between tabs
        _profiles.Draw(ui, fs, _german);
        ui.Separator();
        DrawStatus(ui, effective);
        ui.Spacing();

        if (ui.BeginTabBar("pages"))
        {
            foreach (var page in SettingCatalog.Pages)
            {
                if (!ui.BeginTab(Texts.Section(page.Key, _german) + "###" + page.Key)) continue;
                using (ui.Id(page.Key))
                {
                    if (page.Key == "world") DrawWorldNotes(ui);
                    if (page.Key == "salvage") salvage.Draw(ui, fs, _german, (effective ?? _edit).SalvageConfirm);
                    foreach (var group in page.Groups)
                    {
                        ui.Spacing();
                        if (group.Heading is { } heading) ui.Separator(Texts.Section(heading, _german));
                        var noted = false;   // the "Loot corpses only" note, once per group above its first greyed entry
                        foreach (var spec in group.Settings)
                            using (ui.Id(spec.Key))
                            {
                                var resting = SettingCatalog.RestsWhileCorpsesOnly(spec.Key, _edit);
                                if (resting && !noted)
                                {
                                    noted = true;
                                    Muted(ui, T("corpsesOnlyRests"));
                                }
                                if (DrawEntry(ui, spec, fs, line, effective, resting)) restartPending = true;
                            }
                    }
                }
                ui.EndTab();
            }
            ui.EndTabBar();
        }
        if (!_popupDrawn) CommitPopupEdit();   // tab switched: the old slider cannot report deactivation

        ui.Spacing();
        ui.Separator();
        ui.TextDisabled(T("footer"));
        if (link.SaveError is { } error) ui.TextWrapped(error);
        if (link.TooLarge) ui.TextWrapped(T("settingsTooLarge"));
        if (restartPending) ui.Text(Orange, T("restartNote"));
        ui.Spacing();
        if (ui.Button(string.Format(T("close"), keys.Menu()) + "###close")) Close();
    }

    /// <summary>Auto loot on or off and its key; how many settings the server caps; waiting for the server; data still
    /// loading.</summary>
    private void DrawStatus(UiDraw ui, PersonalSettings? effective)
    {
        var on = (effective ?? _edit).Looting;
        ui.Text(on ? OnGreen : Orange, T(on ? "statusOn" : "statusOff"));
        ui.SameLine();
        ui.TextDisabled(string.Format(T("statusKey"), keys.Toggle()));
        if (focus.Current is { } item and not 0)
        {
            var name = data.Items.TryGet(item, out var row) ? ItemTable.DisplayOf(row, _german) : "#" + item;
            ui.Text(OnGreen, Texts.Format("focusStatus", _german, name, keys.Focus()));
            ui.Tooltip(T("focusHelp"));
            ui.SameLine();
            if (ui.SmallButton(T("focusStop") + "###focusStop")) command(Net.CommandKind.ClearFocus);
        }
        else
        {
            ui.TextDisabled(Texts.Format("focusKey", _german, keys.Focus()));
            ui.Tooltip(T("focusHelp"));
        }
        if (effective is not null)
        {
            var capped = SettingValues.Differing(_edit, effective).Count();
            if (capped > 0) ui.Text(Orange, string.Format(T("statusCapped"), capped));
        }
        else if (KClient.IsRemote) ui.TextWrapped(T("statusWaiting"));
        if (data.Items.All.Count == 0) ui.TextDisabled(T("statusLoading"));
    }

    private void DrawWorldNotes(UiDraw ui)
    {
        ui.TextWrapped(link.World is null ? T("readOnlyServer") : link.WorldFromMenu ? T("menuNote") : T("hostNote"));
        ui.TextDisabled(T("defaultsNote"));
    }

    /// <summary>One setting. Returns true while a restart is pending for it (the `*`). <paramref name="resting"/>: "Loot
    /// corpses only" decides it now, so it is shown greyed out with the player's own value and cannot be changed.</summary>
    private bool DrawEntry(UiDraw ui, SettingSpec spec, float fs, float line, PersonalSettings? effective, bool resting = false)
    {
        var label = Texts.Label(spec.Key, _german);
        var help = Texts.Help(spec.Key, _german);
        if (spec.Owner == SettingOwner.Personal && link.IsFromServer(spec.Key))
        {
            // a Kiln server sets it while connected (its locked settings, or [Synced]): its value, greyed out, read-only
            DrawResting(ui, spec, fs, label, T("setByServerHelp") + "\n\n" + help, T("setByServer"));
            return false;
        }
        if (spec.Owner == SettingOwner.Personal && resting)
        {
            DrawResting(ui, spec, fs, label, T("corpsesOnlyRestsHelp") + "\n\n" + help);
            return false;
        }
        if (spec.Owner == SettingOwner.Personal)
        {
            DrawPersonal(ui, spec, fs, line, label, help);
            if (effective is not null && !SettingValues.IsList(spec.Kind)
                && !Equals(SettingValues.Get(_edit, spec.Key), SettingValues.Get(effective, spec.Key)))
            {
                ui.TextDisabled(string.Format(T("serverApplies"), SettingValues.Describe(spec, effective, _german)));
                ui.Tooltip(help);
            }
            return false;
        }
        return DrawWorld(ui, spec, fs, label, help);
    }

    // ---------------------------------------------------------------- personal

    /// <summary>A setting "Loot corpses only" decides now, or one a server sets while connected (<paramref name="tag"/>
    /// "Set by the server" after the label): its check box or slider in the look's muted colour, showing the value in use
    /// (the player's own, or the server's), which nothing here changes (a click or a drag is dropped; the next frame shows
    /// the saved value again). The tooltip says why.</summary>
    private void DrawResting(UiDraw ui, SettingSpec spec, float fs, string label, string tip, string? tag = null)
    {
        var muted = ui.Palette.TextMuted;
        // a setting the server sets (tag "Set by the server"): its value as text for the kinds without a muted widget
        if (tag is not null) label = label + "  (" + tag + ")";
        using (ui.PushColor(UiColorSlot.Text, muted))
        using (ui.PushColor(UiColorSlot.CheckMark, muted))
        using (ui.PushColor(UiColorSlot.SliderGrab, muted))
        {
            switch (spec.Kind)
            {
                case WidgetKind.Bool:
                    var b = SettingValues.GetBool(_edit, spec.Key);
                    ui.Checkbox(label, ref b);   // shown, never saved
                    ui.Tooltip(tip);
                    break;
                case WidgetKind.Meters or WidgetKind.Seconds:
                    var v = SettingValues.GetFloat(_edit, spec.Key);
                    FormattedSlider(ui, spec, fs, ref v, label, tip);   // shown, never saved
                    break;
                case WidgetKind.Pick:
                    ui.TextDisabled(label + ": " + SettingValues.Describe(spec, _edit, _german));   // the player's own choice
                    ui.Tooltip(tip);
                    break;
                case WidgetKind.Count or WidgetKind.Choice when tag is not null:
                    ui.TextDisabled(label + ": " + SettingValues.Describe(spec, _edit, _german));   // the server's value
                    ui.Tooltip(tip);
                    break;
                default:
                    ui.TextDisabled(label);
                    ui.Tooltip(tip);
                    break;
            }
        }
    }

    /// <summary>A note in the look's muted colour, wrapped to the window's width.</summary>
    private static void Muted(UiDraw ui, string text)
    {
        using (ui.PushColor(UiColorSlot.Text, ui.Palette.TextMuted)) ui.TextWrapped(text);
    }

    private void DrawPersonal(UiDraw ui, SettingSpec spec, float fs, float line, string label, string help)
    {
        switch (spec.Kind)
        {
            case WidgetKind.Bool:
                var b = SettingValues.GetBool(_edit, spec.Key);
                if (ui.Checkbox(label, ref b))
                {
                    SettingValues.Set(_edit, spec.Key, b);
                    link.Commit(_edit);
                }
                ui.Tooltip(help);
                break;
            case WidgetKind.Meters or WidgetKind.Seconds:
                var v = SettingValues.GetFloat(_edit, spec.Key);
                var (changed, released) = FormattedSlider(ui, spec, fs, ref v, label, help);
                if (changed)
                {
                    SettingValues.Set(_edit, spec.Key, SettingValues.Round(spec.Kind, v));
                    _dragging = true;
                }
                if (released)
                {
                    _dragging = false;
                    link.Commit(_edit);   // saved when released
                }
                break;
            case WidgetKind.Count:
                var n = (int)SettingValues.GetFloat(_edit, spec.Key);
                var (moved, done) = CountSlider(ui, spec, fs, ref n, label, help);
                if (moved)
                {
                    SettingValues.Set(_edit, spec.Key, n);
                    _dragging = true;
                }
                if (done)
                {
                    _dragging = false;
                    link.Commit(_edit);
                }
                break;
            case WidgetKind.Choice:
                var names = SettingValues.ChoiceNames(typeof(PersonalSettings), spec.Key);
                var shown = names.Select(v => Texts.Get(spec.Key + "." + v, _german)).ToArray();
                var index = SettingValues.ChoiceIndex(_edit, spec.Key);
                ui.NextItemWidth(fs * 16f);
                if (ui.Combo("##choice", ref index, shown) && index >= 0 && index < names.Count)
                {
                    SettingValues.Set(_edit, spec.Key, names[index]);
                    link.Commit(_edit);
                }
                ui.Tooltip(help);
                ui.SameLine();
                ui.Text(label);
                ui.Tooltip(help);
                break;
            case WidgetKind.Pick:
                DrawPick(ui, spec, label, help);
                break;
            case WidgetKind.ItemList:
                DrawItemList(ui, spec, fs, line, label, help);
                break;
            case WidgetKind.SalvageRules:
                var rules = SalvageRuleEditor.Draw(ui, fs, _german, _edit.SalvageRules ?? "", label, help);
                if (rules is not null)
                {
                    _edit.SalvageRules = rules;
                    link.Commit(_edit);
                }
                break;
            case WidgetKind.CarryLimits:
                var carry = _carry.Draw(ui, fs, line, _german, _edit.CarryLimits ?? "", label, help);
                if (carry is not null)
                {
                    _edit.CarryLimits = carry;
                    link.Commit(_edit);
                }
                break;
        }
        if (spec.Key == "visibleOnly")
        {
            if (link.Info is { LineOfSight: false }) ui.TextWrapped(T("lineOfSightMissing"));
            var show = sightRays.Enabled;
            if (sightRays.FromServer)
            {
                using (ui.PushColor(UiColorSlot.Text, ui.Palette.TextMuted))
                using (ui.PushColor(UiColorSlot.CheckMark, ui.Palette.TextMuted))
                    ui.Checkbox(T("debugSightRays") + "  (" + T("setByServer") + ")###debugSightRays", ref show);   // shown, never saved
                ui.Tooltip(T("setByServerHelp") + "\n\n" + T("debugSightRaysHelp"));
            }
            else
            {
                if (ui.Checkbox(T("debugSightRays") + "###debugSightRays", ref show))
                    link.Post(() => sightRays.Save(show));
                ui.Tooltip(T("debugSightRaysHelp"));
            }
            if (sightRays.SaveError is { } error) ui.TextWrapped(error);
        }
        if (spec.Key == "skipNotice") DrawPopupPlace(ui, fs);
        // 0.2.8: the height window is the fallback where line of sight does not decide
        if (spec.Key == "heightBelow" && link.Info is { LineOfSight: true } && _edit.VisibleOnly)
            ui.TextWrapped(T("heightFallbackOnly"));
    }

    /// <summary>A picker (0.2.25): the label, then one button per option, the chosen one in the accent colour (Choice). A
    /// click on another option saves it at once.</summary>
    private void DrawPick(UiDraw ui, SettingSpec spec, string label, string help)
    {
        ui.Text(label);
        ui.Tooltip(help);
        var names = SettingValues.ChoiceNames(typeof(PersonalSettings), spec.Key);
        var chosen = SettingValues.ChoiceIndex(_edit, spec.Key);
        for (var i = 0; i < names.Count; i++)
        {
            if (Choice(ui, Texts.Get(spec.Key + "." + names[i], _german) + "###" + names[i], i == chosen) && i != chosen)
            {
                SettingValues.Set(_edit, spec.Key, names[i]);
                link.Commit(_edit);
            }
            ui.Tooltip(help);
        }
    }

    /// <summary>The skip list or the only list. The one that decides now (itemFilter) is open; the other is folded under
    /// a header that says it is not used. "Only this" on a suggestion switches to Only with that one item.</summary>
    private void DrawItemList(UiDraw ui, SettingSpec spec, float fs, float line, string label, string help)
    {
        var isOnly = spec.Key == "onlyList";
        var editor = isOnly ? _only : _ignore;
        var deciding = isOnly == (_edit.ItemFilter == FilterMode.Only);
        if (!deciding && !ui.CollapsingHeader(string.Format(T("listUnused"), label) + "###fold"))
            return;
        var raw = editor.Draw(ui, fs, line, _german, (isOnly ? _edit.OnlyList : _edit.SkipList) ?? "", label, help);
        if (raw is not null)
        {
            if (isOnly) _edit.OnlyList = raw;
            else _edit.SkipList = raw;
            link.Commit(_edit);   // every change is saved at once
        }
        if (editor.GatherOnly is { } row)
        {
            editor.GatherOnly = null;
            _edit.ItemFilter = FilterMode.Only;
            _edit.OnlyList = CarryLimitRows.ItemEntry(row);
            link.Commit(_edit);
        }
    }

    /// <summary>A whole-number slider with its value (or the zero text) drawn over it, then the label.</summary>
    private (bool Changed, bool Released) CountSlider(UiDraw ui, SettingSpec spec, float fs, ref int v, string label, string help)
    {
        ui.NextItemWidth(fs * 10f);
        bool changed;
        if (ui.HasLayout)
            using (ui.PushColor(UiColorSlot.Text, Clear)) changed = ui.Slider("##count", ref v, (int)spec.Min, (int)spec.Max);
        else changed = ui.Slider("##count", ref v, (int)spec.Min, (int)spec.Max);
        var it = ui.LastItem;
        v = Math.Clamp(v, (int)spec.Min, (int)spec.Max);
        if (ui.HasLayout)
            Centered(ui, it, v == 0 && spec.ZeroText is { } zero ? T(zero) : v.ToString(CultureInfo.InvariantCulture));
        ui.Tooltip(help);
        ui.SameLine();
        ui.Text(label);
        ui.Tooltip(help);
        return (changed, it.Deactivated);
    }

    /// <summary>A slider that shows "%.0f m" / "%.1f s" (Kiln's slider has no format: its own text is drawn clear and
    /// the value drawn over it), then the label. Returns (changed, released after a change).</summary>
    private (bool Changed, bool Released) FormattedSlider(UiDraw ui, SettingSpec spec, float fs, ref float v, string label, string help)
    {
        ui.NextItemWidth(fs * 10f);
        bool changed;
        if (ui.HasLayout)
            using (ui.PushColor(UiColorSlot.Text, Clear)) changed = ui.Slider("##slider", ref v, spec.Min, spec.Max);
        else changed = ui.Slider("##slider", ref v, spec.Min, spec.Max);
        var it = ui.LastItem;
        if (ui.HasLayout)
            Centered(ui, it, SettingValues.Round(spec.Kind, v) == 0 && spec.ZeroText is { } zero ? T(zero) : SettingValues.Format(spec.Kind, v));
        ui.Tooltip(help);
        ui.SameLine();
        ui.Text(label);
        ui.Tooltip(help);
        v = Math.Clamp(v, spec.Min, spec.Max);
        return (changed, it.Deactivated);
    }

    private static void Centered(UiDraw ui, UiItem it, string text)
    {
        var (w, h) = ui.MeasureText(text);
        ui.DrawText(UiLayer.Window, it.MinX + (it.Width - w) / 2f, it.MinY + (it.Height - h) / 2f, text, ValueText);
    }

    // ---------------------------------------------------------------- the Skipped note's place and size (0.2.23)

    /// <summary>Where the Skipped note shows and how big, folded away under its switch: Kiln's place (the default) or a
    /// corner picked on a small picture of the screen (the note's spot drawn in it), the distance from that corner and
    /// the size on sliders (greyed out at Kiln's place), Move on screen (drag a sample note) and Reset position. Every
    /// change is in use at once; a slider is saved when let go.</summary>
    private void DrawPopupPlace(UiDraw ui, float fs)
    {
        if (!ui.CollapsingHeader(T("popupHeading") + "###popupPlace"))
        {
            CommitPopupEdit();
            return;
        }
        if (popup.FromServer)
        {
            // a Kiln server sets the note's place or size while connected: nothing here can change it now
            CommitPopupEdit();
            Muted(ui, T("setByServer") + ": " + T("setByServerHelp"));
            return;
        }
        _popupDrawn = true;
        var place = (_popupEdit ?? popup.Current).Normalized();
        var own = place.Own;
        var moving = popup.Moving;

        if (Choice(ui, T("popupDefault") + "###popupDefault", !own)) PickCorner(place, PopupCorner.Default);
        ui.Tooltip(T("popupDefaultHelp"));
        DrawCorners(ui, fs, place);

        // the distance from the corner and the size: only with a corner (Kiln's place keeps Kiln's own)
        var right = PopupLayout.Right(place.Corner);
        var bottom = PopupLayout.Bottom(place.Corner);
        var edit = place.Clone();
        var x = edit.OffsetX;
        var (xMoved, xDone) = PopupSlider(ui, fs, "##offsetX", ref x, 0, PopupLayout.MaxOffset,
            T(right ? "popupFromRight" : "popupFromLeft"), T("popupOffsetHelp"), own);
        var y = edit.OffsetY;
        var (yMoved, yDone) = PopupSlider(ui, fs, "##offsetY", ref y, 0, PopupLayout.MaxOffset,
            T(bottom ? "popupFromBottom" : "popupFromTop"), T("popupOffsetHelp"), own);
        var size = edit.Size;
        var (sizeMoved, sizeDone) = PopupSizeSlider(ui, fs, ref size, own);
        if (own && (xMoved || yMoved || sizeMoved))
        {
            if (xMoved) edit.OffsetX = MathF.Round(x, 1);
            if (yMoved) edit.OffsetY = MathF.Round(y, 1);
            if (sizeMoved) edit.Size = size;
            _popupEdit = edit.Normalized();
        }
        if ((xDone || yDone || sizeDone) && _popupEdit is { } done)
        {
            _popupEdit = null;
            popup.Commit(done);
        }
        if (_popupEdit is { } held) popup.Preview(held);   // drawn (with the sample note) while the slider is held
        if (!own) Muted(ui, T("popupPickFirst"));

        if (ui.Button(T(moving ? "popupMoveDone" : "popupMove") + "###popupMove"))
        {
            if (!moving) CommitPopupEdit();
            popup.SetMoving(!moving);
        }
        ui.Tooltip(T("popupMoveHelp"));
        ui.SameLine();
        if (ui.Button(T("popupReset") + "###popupReset"))
        {
            var latest = (_popupEdit ?? popup.Current).Normalized();
            _popupEdit = null;
            popup.SetMoving(false);
            popup.Commit(latest.ResetPosition());
        }
        ui.Tooltip(T("popupResetHelp"));
        if (moving) ui.Text(OnGreen, T("popupMoveHint"));
        if (popup.SaveError is { } error) ui.TextWrapped(error);
    }

    private void PickCorner(PopupSettings place, PopupCorner corner)
    {
        _popupEdit = null;
        popup.Commit(new PopupSettings { Corner = corner, Size = place.Size });   // right in the corner: no offsets
    }

    private static string Percent(float v) => MathF.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture) + " %";

    /// <summary>The corner picker: a small picture of the screen with the note's spot in it and a button in each corner
    /// (the chosen one in the accent colour).
    /// Without kiln.ui's layout calls: one button per corner in a row.</summary>
    private void DrawCorners(UiDraw ui, float fs, PopupSettings place)
    {
        PopupCorner[] corners = [PopupCorner.TopLeft, PopupCorner.TopRight, PopupCorner.BottomLeft, PopupCorner.BottomRight];
        if (!ui.HasLayout)
        {
            foreach (var corner in corners)
            {
                if (corner != PopupCorner.TopLeft) ui.SameLine();
                if (Choice(ui, T("popupCorner." + corner) + "###" + corner, place.Corner == corner)) PickCorner(place, corner);
            }
            return;
        }
        var screenW = ui.Width > 0 ? ui.Width : 16f;
        var screenH = ui.Height > 0 ? ui.Height : 9f;
        var mw = fs * 12f;
        var mh = mw * Math.Clamp(screenH / screenW, 0.4f, 1f);
        var start = ui.Cursor;
        ui.Space(mw, mh);
        var area = ui.LastItem;
        var after = ui.Cursor;
        var p = ui.Palette;
        var s = ui.Scale;
        ui.DrawRect(UiLayer.Window, area.MinX, area.MinY, area.MaxX, area.MaxY, p.FrameBackground, 4 * s);
        ui.DrawRect(UiLayer.Window, area.MinX, area.MinY, area.MaxX, area.MaxY, p.Border, 4 * s, Math.Max(1, s));
        if (place.Own)
        {
            // The note is drawn outside F8. Kiln's ember look uses that same display scale.
            // Return to the player's font before measuring the sample, just as SkippedPopup does.
            float noteScale;
            using (ui.Look(UiStyle.Kiln)) noteScale = PopupLayout.SafeScale(ui.Scale);
            var text = NoticeText.For(NoticeKind.LeftBehind, T("popupSampleItem"), keys.Menu(), _german, Texts.Get) ?? "";
            Span<PopupBox> box = stackalloc PopupBox[1];
            var size = ui.MeasureText(text, PopupLayout.TextPixels(noteScale));
            if (PopupLayout.Layout(place, screenW, screenH, noteScale, [size], box) == 1)
            {
                var b = box[0];
                ui.DrawRect(UiLayer.Window, area.MinX + b.X0 / screenW * mw, area.MinY + b.Y0 / screenH * mh,
                    area.MinX + b.X1 / screenW * mw, area.MinY + b.Y1 / screenH * mh, p.Accent.WithAlpha(200), 2 * s);
            }
        }
        var cw = fs * 1.8f;
        var ch = fs * 1.1f;
        var pad = fs * 0.35f;
        foreach (var corner in corners)
        {
            ui.SetCursor(start.X + (PopupLayout.Right(corner) ? mw - pad - cw : pad),
                start.Y + (PopupLayout.Bottom(corner) ? mh - pad - ch : pad));
            if (Choice(ui, "###corner" + corner, place.Corner == corner, cw, ch)) PickCorner(place, corner);
            ui.Tooltip(T("popupCorner." + corner) + "\n" + T("popupCornerHelp"));
        }
        ui.SetCursor(after.X, after.Y);
    }

    /// <summary>A button that shows whether it is the one chosen: the look's accent colour, its text in whichever of
    /// <see cref="ChosenInk"/> and the look's text colour reads better on it (<see cref="ChosenText"/>; 0.2.26: the
    /// look's light text on the game look's gold was hard to read).</summary>
    private static bool Choice(UiDraw ui, string label, bool chosen, float width = 0, float height = 0)
    {
        if (!chosen) return ui.Button(label, width, height);
        var p = ui.Palette;
        var accent = p.Accent;
        using (ui.PushColor(UiColorSlot.Button, accent))
        using (ui.PushColor(UiColorSlot.ButtonHovered, accent))
        using (ui.PushColor(UiColorSlot.ButtonActive, accent))
        using (ui.PushColor(UiColorSlot.Text, ChosenText(accent, p.Text)))
            return ui.Button(label, width, height);
    }

    /// <summary>The dark text of a chosen button on a light accent (gold, ember orange): a warm near-black.</summary>
    internal static readonly Color ChosenInk = new(26, 22, 18);

    /// <summary>The text colour of a chosen button on <paramref name="accent"/>: <see cref="ChosenInk"/> or the look's
    /// <paramref name="text"/>, whichever has the higher contrast with it (WCAG's ratio; ink when equal). A light accent
    /// such as the game look's gold gets dark text, a dark accent keeps the look's light text. Alpha is not counted.</summary>
    internal static Color ChosenText(Color accent, Color text) =>
        Contrast(accent, ChosenInk) >= Contrast(accent, text) ? ChosenInk : text;

    /// <summary>WCAG 2's contrast ratio of two colours, 1 to 21.</summary>
    internal static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>WCAG 2's relative luminance of an sRGB colour, 0 (black) to 1 (white).</summary>
    private static double Luminance(Color c)
    {
        static double Lin(byte v)
        {
            var x = v / 255.0;
            return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    /// <summary>A slider with its percent drawn over it, then the label; greyed out and unchanged while
    /// <paramref name="enabled"/> is false. Returns (changed, released).</summary>
    private static (bool Changed, bool Released) PopupSlider(UiDraw ui, float fs, string id, ref float v, float min, float max,
        string label, string help, bool enabled)
    {
        var before = v;
        bool changed;
        UiItem it;
        using (enabled ? default : ui.PushColor(UiColorSlot.SliderGrab, ui.Palette.TextMuted))
        {
            ui.NextItemWidth(fs * 10f);
            if (ui.HasLayout)
                using (ui.PushColor(UiColorSlot.Text, Clear)) changed = ui.Slider(id, ref v, min, max);
            else changed = ui.Slider(id, ref v, min, max);
            it = ui.LastItem;
        }
        if (!enabled)
        {
            v = before;   // shown, never changed
            changed = false;
        }
        v = Math.Clamp(v, min, max);
        if (ui.HasLayout) Centered(ui, it, Percent(v));
        ui.Tooltip(help);
        ui.SameLine();
        if (enabled) ui.Text(label);
        else ui.TextDisabled(label);
        ui.Tooltip(help);
        return (changed, enabled && it.Deactivated);
    }

    // Real percent bounds (50-200): normal keyboard/controller navigation advances without rounding back to the old size,
    // fast tweak cannot multiply a 10-step jump by 5 (+50 %), and Ctrl+Click numeric entry edits actual percents.
    private (bool Changed, bool Released) PopupSizeSlider(UiDraw ui, float fs, ref int size, bool enabled)
    {
        var before = size;
        bool changed;
        UiItem it;
        using (enabled ? default : ui.PushColor(UiColorSlot.SliderGrab, ui.Palette.TextMuted))
        {
            ui.NextItemWidth(fs * 10f);
            if (ui.HasLayout)
                using (ui.PushColor(UiColorSlot.Text, Clear)) changed = ui.Slider("##size", ref size, PopupLayout.MinSize, PopupLayout.MaxSize);
            else changed = ui.Slider("##size", ref size, PopupLayout.MinSize, PopupLayout.MaxSize);
            it = ui.LastItem;
        }
        if (!enabled)
        {
            size = before;
            changed = false;
        }
        size = Math.Clamp(size, PopupLayout.MinSize, PopupLayout.MaxSize);
        if (ui.HasLayout) Centered(ui, it, Percent(size));
        ui.Tooltip(T("popupSizeHelp"));
        ui.SameLine();
        if (enabled) ui.Text(T("popupSize"));
        else ui.TextDisabled(T("popupSize"));
        ui.Tooltip(T("popupSizeHelp"));
        return (changed, enabled && it.Deactivated);
    }

    // ---------------------------------------------------------------- world settings and limits

    private bool DrawWorld(UiDraw ui, SettingSpec spec, float fs, string label, string help)
    {
        var world = link.World;
        if (world is null)
        {
            DrawReadOnly(ui, spec, label, help);
            return false;
        }
        object holder = spec.Owner == SettingOwner.Limit ? world.Value.Limits : world.Value;
        switch (spec.Kind)
        {
            case WidgetKind.Bool:
                var b = SettingValues.GetBool(holder, spec.Key);
                var pending = false;
                // the window shows the saved value; the `*` says the running world started with the other one
                if (spec.NeedsRestart) pending = SettingSpec.RestartPending(b, link.WorldEnabledInEffect);
                if (ui.Checkbox(label, ref b)) link.CommitWorld(spec.Path, b);
                ui.Tooltip(help);
                if (pending)
                {
                    ui.SameLine();
                    ui.Text(Orange, "*");
                }
                return pending;
            case WidgetKind.Meters:
                var v = _worldDrag.TryGetValue(spec.Key, out var d) ? d : SettingValues.GetFloat(holder, spec.Key);
                var (changed, released) = FormattedSlider(ui, spec, fs, ref v, label, help);
                if (changed) _worldDrag[spec.Key] = SettingValues.RoundMeters(v);
                if (released && _worldDrag.Remove(spec.Key, out var done)) link.CommitWorld(spec.Path, done);
                return false;
            case WidgetKind.Stack:
                DrawStack(ui, fs, world.Value.MaxStack, label, help);
                return false;
        }
        return false;
    }

    /// <summary>The log slider with "Default" at 0, the number field with -/+ (100; Ctrl 1000), then the
    /// label. Saved when the slider is released, the field is left, or a step button is pressed.</summary>
    private void DrawStack(UiDraw ui, float fs, int saved, string label, string help)
    {
        var value = _stackDrag ?? saved;
        var pos = StackField.ToPosition(value);
        ui.NextItemWidth(fs * 10f);
        bool moved;
        if (ui.HasLayout)
            using (ui.PushColor(UiColorSlot.Text, Clear)) moved = ui.Slider("##slider", ref pos, 0, StackField.Positions);
        else moved = ui.Slider("##slider", ref pos, 0, StackField.Positions);
        var it = ui.LastItem;
        if (moved) value = (_stackDrag = StackField.FromPosition(pos)).Value;
        if (ui.HasLayout) Centered(ui, it, StackField.Label(value, T("default")));
        ui.Tooltip(help);
        if (it.Deactivated && _stackDrag is { } dragged) CommitStack(dragged);

        ui.SameLine();
        ui.NextItemWidth(fs * 4.5f);
        if (!_stackTextActive) _stackText = StackField.Text(value);
        if (ui.InputText("##input", ref _stackText, 16) && StackField.Parse(_stackText) is { } typed) _stackDrag = typed;
        var field = ui.LastItem;
        _stackTextActive = field.Active;
        ui.Tooltip(help);
        if (field.Deactivated && _stackDrag is { } entered) CommitStack(entered);
        var ctrl = ui.HasLayout && (ui.HeldMods & KeyMods.Ctrl) != 0;
        ui.SameLine();
        if (ui.SmallButton("-")) CommitStack(StackField.Stepped(value, -1, ctrl));
        ui.SameLine();
        if (ui.SmallButton("+")) CommitStack(StackField.Stepped(value, +1, ctrl));
        ui.SameLine();
        ui.Text(label);
        ui.Tooltip(help);
    }

    private void CommitStack(int value)
    {
        _stackDrag = null;
        _stackTextActive = false;
        link.CommitWorld("maxStack", StackField.Clamp(value));
    }

    // ---------------------------------------------------------------- joined: what the server says

    private void DrawReadOnly(UiDraw ui, SettingSpec spec, string label, string help)
    {
        var info = link.Info;
        string value;
        if (info is null) value = "–";
        else if (spec.Key == "maxStack") value = StackField.Label(info.MaxStack, T("default"));
        else if (spec.Key == "backpackCheat") value = OnOff(info.BackpackCheat);
        else if (spec.Key == "enabled") value = OnOff(info.Enabled);   // in effect in the server's world
        else if (spec.Owner == SettingOwner.Limit && info.Limits is { } limits)
            value = SettingValues.Describe(spec, limits, _german);
        else value = "–";
        ui.TextDisabled($"{label}: {value}");
        ui.Tooltip(help);
    }

    private string OnOff(bool on) => _german ? (on ? "an" : "aus") : (on ? "on" : "off");
}
