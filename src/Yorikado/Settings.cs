using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Yorikado;

partial class Shell
{
    // All values belong to the simulation. No display, registry or input APIs are called.
    private sealed record StationSettings(
        int Resolution = 0, int RefreshRate = 3, int Scale = 0, bool NightLight = false,
        int Speed = 10, bool Acceleration = false, int PrimaryButton = 0,
        int Output = 0, int Volume = 75, bool Microphone = true,
        int Layout = 0, int Delay = 1, int Repeat = 2,
        string Language = "ru", bool Motion = true, string Cover = "profile");

    private static readonly string[] SettingsTabs = ["display", "mouse", "sound", "keyboard", "interface"];
    private static readonly string[] SettingsIcons = ["monitor", "mouse", "volume", "keyboard", "palette"];
    private static readonly string[] SettingsCovers = ["profile", "login", "clouds"];
    private static readonly string[] SettingsLanguages = ["ru", "en"];

    private StationSettings savedPc = new();
    private StationSettings draftPc = new();
    private int settingsTab;
    private string? settingsFocus;
    private long? videoPreviewStart;

    private readonly Dictionary<Guid, StationSettings> profileSettings = new();
    private Guid settingsOwner;
    private StationSettings? loginPreferences;

    private void RestoreSettings()
    {
        loginPreferences = new(Volume: volume, Language: locale, Motion: animations);
        settingsOwner = session.ProfileId;
        if (profileSettings.TryGetValue(settingsOwner, out var saved))
        {
            draftPc = savedPc = saved with { Cover = session.Cover };
            volume = savedPc.Volume;
            animations = savedPc.Motion;
            if (locale != savedPc.Language) SetLocale(savedPc.Language);
        }
        else draftPc = savedPc = loginPreferences with { Cover = session.Cover };
    }

    private void ResetSettings()
    {
        // Name edits and switching between phone/code login do not change the account key.
        if (settingsOwner != Guid.Empty)
            profileSettings[settingsOwner] = savedPc with { Volume = volume, Language = locale, Motion = animations };
        if (loginPreferences is { } original)
        {
            volume = original.Volume;
            animations = original.Motion;
            if (locale != original.Language) SetLocale(original.Language);
        }
        settingsOwner = Guid.Empty;
        loginPreferences = null;
        videoPreviewStart = null;
        settingsTab = 0;
        settingsFocus = null;
        draftPc = savedPc = new();
    }

    private void SyncSharedSettings()
    {
        // A volume or language change outside this page wins over an older draft.
        if (savedPc.Volume != volume) draftPc = draftPc with { Volume = volume };
        if (savedPc.Language != locale) draftPc = draftPc with { Language = locale };
        if (savedPc.Motion != animations) draftPc = draftPc with { Motion = animations };
        if (savedPc.Cover != session.Cover) draftPc = draftPc with { Cover = session.Cover };
        savedPc = savedPc with { Volume = volume, Language = locale, Motion = animations, Cover = session.Cover };
    }

    private bool CanLeaveSettings(Action leave)
    {
        if (videoPreviewStart.HasValue) return false;
        SyncSharedSettings();
        if (savedPc == draftPc) return true;
        Dialog(T("s.changes"), T("s.changesHint"),
            (T("s.save"), () => ApplyPc(leave)),
            (T("s.discard"), () => { draftPc = savedPc; leave(); }
        ),
            (T("s.stay"), () => { }
        ));
        return false;
    }

    private void ApplyPc(Action? leave = null)
    {
        SyncSharedSettings();
        if (videoPreviewStart.HasValue) return;
        if (draftPc.Resolution == savedPc.Resolution && draftPc.RefreshRate == savedPc.RefreshRate &&
            draftPc.Scale == savedPc.Scale)
        {
            CommitPc(leave);
            return;
        }
        videoPreviewStart = Stopwatch.GetTimestamp();
        Dialog(T("s.keepMode"), CountdownText(15),
            (T("s.keep"), () =>
            {
                if (videoPreviewStart is not long start) return;
                if (Stopwatch.GetElapsedTime(start).TotalSeconds >= 15) RevertPc();
                else CommitPc(leave);
            }
        ),
            (T("s.revert"), RevertPc));
    }

    private void CommitPc(Action? leave)
    {
        videoPreviewStart = null;
        savedPc = draftPc;
        volume = savedPc.Volume;
        animations = savedPc.Motion;
        session.Cover = savedPc.Cover;
        if (locale != savedPc.Language) SetLocale(savedPc.Language);
        if (leave != null) leave();
        else RedrawSettings("s.apply");
        Toast(T("s.saved"));
    }

    private void RevertPc()
    {
        videoPreviewStart = null;
        draftPc = savedPc;
        RedrawSettings("s.apply");
        Toast(T("s.restored"));
    }

    private bool CancelSettingsPrompt()
    {
        if (videoPreviewStart == null) return false;
        CloseModal();
        RevertPc();
        return true;
    }

    private string CountdownText(int remaining) => string.Format(T("s.countdown"), remaining);

    private void TickSettings()
    {
        if (videoPreviewStart is not long start) return;
        var left = 15 - (int)Stopwatch.GetElapsedTime(start).TotalSeconds;
        if (left <= 0) CancelSettingsPrompt();
        else if (dialogBody != null) dialogBody.Text = CountdownText(left);
    }

    private void RedrawSettings(string focus)
    {
        settingsFocus = focus;
        Refresh();
    }

    private FrameworkElement SettingsView()
    {
        SyncSharedSettings();
        var page = new Grid { Width = 1672, Height = 763 };
        Put(page, Txt(T("s.title"), 38, true), 56, 14);

        void Place(Button button, string focusKey, double x, double y)
        {
            Put(page, button, x, y);
            AutomationProperties.SetAutomationId(button, focusKey);
            if (settingsFocus != focusKey) return;
            settingsFocus = null;
            FocusLater(button);
        }

        bool switchingTab = settingsFocus == "s." + SettingsTabs[settingsTab];
        const double left = 408, width = 1208;
        Put(page, Box(1, 631, Line, 0, Clear), 362, 92);
        for (var index = 0; index < SettingsTabs.Length; index++)
        {
            int tab = index;
            var key = "s." + SettingsTabs[tab];
            var active = tab == settingsTab;
            var label = new Grid { Width = 274, Height = 54 };
            if (active) Put(label, Box(3, 26, Accent, 1, Clear), 0, 14);
            Put(label, Icon(SettingsIcons[tab], 23, active ? White : Muted), 24, 15);
            Put(label, Txt(T(key), 20, active, active ? White : Muted), 65, 13);
            var button = Btn(label, () =>
            {
                if (active) return;
                settingsTab = tab;
                RedrawSettings(key);
            }, 274, 54, bg: Clear, radius: 6);
            AutomationProperties.SetName(button, T(key));
            button.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Up or Key.Down)) return;
                int next = Math.Clamp(tab + (e.Key == Key.Up ? -1 : 1), 0, SettingsTabs.Length - 1);
                e.Handled = true;
                if (next == tab) return;
                settingsTab = next;
                RedrawSettings("s." + SettingsTabs[next]);
            };
            Place(button, key, 56, 92 + tab * 62);
        }

        var details = new Grid { Width = 1672, Height = 763 };
        page.Children.Add(details);
        if (switchingTab) AnimateIn(details, 135, y: 4, opacity: .48);
        var section = "s." + SettingsTabs[settingsTab];
        var banner = Box(width, 180, Panel, 9, Clear);
        var hardware = new Grid();
        banner.Child = hardware;
        Put(hardware, Txt(T(section + ".title"), 30, true), 34, 48);
        Put(hardware, Txt(T(section + ".subtitle"), 19, false, Muted), 35, 101);
        var preview = new Border { Child = DeviceIllustration() };
        Put(hardware, preview, width - 276, 18);
        Put(details, banner, left, 92);

        void Row(int index, string key, FrameworkElement control)
        {
            var top = 291 + index * 84;
            var row = new Grid { Width = width, Height = 84 };
            var title = Txt(T(key), 20);
            title.HorizontalAlignment = HorizontalAlignment.Left;
            row.Children.Add(title);
            control.VerticalAlignment = VerticalAlignment.Center;
            control.HorizontalAlignment = HorizontalAlignment.Right;
            AutomationProperties.SetName(control, T(key));
            AutomationProperties.SetAutomationId(control, key);
            row.Children.Add(control);
            Put(details, row, left, top);
            Put(details, Box(width, 1, Line, 0, Clear), left, top + 83);
        }

        void Choice(int index, string key, int selected, Action<int> change)
        {
            var options = T(key == "s.cover" ? "covers" : key + ".values").Split('|');
            Row(index, key, SettingChoice(key, options, selected, i =>
            {
                change(i);
                if (key is "s.cover" or "s.resolution") preview.Child = DeviceIllustration();
            }));
        }

        void Toggle(int index, string key, bool value, Action<bool> change) =>
            Row(index, key, SettingSwitch(T(key), value, v =>
            {
                change(v);
                if (key == "s.night") preview.Child = DeviceIllustration();
            }));

        void Range(int index, string key, int value, int min, int max, string suffix, Action<int> change) =>
            Row(index, key, SettingLevel(T(key), value, min, max, suffix, change));

        switch (settingsTab)
        {
            case 0:
                Choice(0, "s.resolution", draftPc.Resolution, i => draftPc = draftPc with { Resolution = i });
                Choice(1, "s.rate", draftPc.RefreshRate, i => draftPc = draftPc with { RefreshRate = i });
                Choice(2, "s.scale", draftPc.Scale, i => draftPc = draftPc with { Scale = i });
                Toggle(3, "s.night", draftPc.NightLight, v => draftPc = draftPc with { NightLight = v });
                break;
            case 1:
                Range(0, "s.speed", draftPc.Speed, 1, 20, "", i => draftPc = draftPc with { Speed = i });
                Toggle(1, "s.accel", draftPc.Acceleration, v => draftPc = draftPc with { Acceleration = v });
                Choice(2, "s.button", draftPc.PrimaryButton, i => draftPc = draftPc with { PrimaryButton = i });
                break;
            case 2:
                Choice(0, "s.output", draftPc.Output, i => draftPc = draftPc with { Output = i });
                Range(1, "s.volume", draftPc.Volume, 0, 100, " %", i => draftPc = draftPc with { Volume = i });
                Toggle(2, "s.mic", draftPc.Microphone, v => draftPc = draftPc with { Microphone = v });
                break;
            case 3:
                Choice(0, "s.layout", draftPc.Layout, i => draftPc = draftPc with { Layout = i });
                Choice(1, "s.delay", draftPc.Delay, i => draftPc = draftPc with { Delay = i });
                Choice(2, "s.repeat", draftPc.Repeat, i => draftPc = draftPc with { Repeat = i });
                break;
            case 4:
                Choice(0, "s.language", Array.IndexOf(SettingsLanguages, draftPc.Language),
                    i => draftPc = draftPc with { Language = SettingsLanguages[i] });
                Toggle(1, "s.motion", draftPc.Motion, v => draftPc = draftPc with { Motion = v });
                Choice(2, "s.cover", Array.IndexOf(SettingsCovers, draftPc.Cover),
                    i => draftPc = draftPc with { Cover = SettingsCovers[i] });
                break;
        }

        var reset = Shell.Row(10, Icon("reset", 21, Muted), Txt(T("s.reset"), 19, false, Muted));
        var resetButton = Btn(reset, () => { draftPc = new(); RedrawSettings("s.reset"); }, 152, 48, bg: Clear);
        AutomationProperties.SetName(resetButton, T("s.reset"));
        Place(resetButton, "s.reset", left - 12, 675);
        Place(Btn(T("s.cancel"), () => { draftPc = savedPc; RedrawSettings("s.cancel"); },
            144, 48, bg: Panel), "s.cancel", 1296, 675);
        Place(Btn(T("s.apply"), () => ApplyPc(), 164, 48, true), "s.apply", 1452, 675);
        return page;
    }

    private Button SettingChoice(string key, string[] options, int selected, Action<int> change)
    {
        selected = Math.Clamp(selected, 0, options.Length - 1);
        var label = new Grid { Width = 286, Height = 44 };
        var current = Txt(options[selected], 18);
        current.MaxWidth = 250;
        current.HorizontalAlignment = HorizontalAlignment.Left;
        label.Children.Add(current);
        Put(label, Icon("down", 19, Muted), 267, 13);
        var popup = new Popup
        {
            Placement = PlacementMode.Bottom,
            VerticalOffset = 4,
            StaysOpen = false,
            AllowsTransparency = true
        };
        Button button = null!;
        button = Btn(label, Open, 320, 46, bg: Panel, radius: 7);
        AutomationProperties.SetName(button, T(key));
        AutomationProperties.SetHelpText(button, options[selected]);
        popup.PlacementTarget = button;
        button.Unloaded += (_, _) => popup.IsOpen = false;
        button.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Down or Key.Up)) return;
            e.Handled = true;
            if (!popup.IsOpen) Open();
        };

        void Open()
        {
            if (popup.IsOpen) { popup.IsOpen = false; return; }
            var items = new StackPanel { Margin = new Thickness(5) };
            for (var i = 0; i < options.Length; i++)
            {
                int index = i;
                var entryLabel = new Grid { Width = 286, Height = 44 };
                var text = Txt(options[index], 18, index == selected);
                text.HorizontalAlignment = HorizontalAlignment.Left;
                text.MaxWidth = 250;
                entryLabel.Children.Add(text);
                if (index == selected) Put(entryLabel, Icon("check", 19, Accent), 267, 13);
                var entry = Btn(entryLabel, () =>
                {
                    selected = index;
                    change(index);
                    current.Text = options[index];
                    AutomationProperties.SetHelpText(button, current.Text);
                    popup.IsOpen = false;
                    button.Focus();
                }, 308, 44, bg: index == selected ? Line : Clear, radius: 5);
                AutomationProperties.SetName(entry, options[index]);
                items.Children.Add(entry);
            }
            var menu = Box(320, options.Length * 44 + 12, Panel, 8, Line);
            menu.Child = items;
            popup.Child = menu;
            menu.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is Key.Escape or Key.Tab)
                {
                    popup.IsOpen = false;
                    button.Focus();
                    if (e.Key == Key.Tab)
                    {
                        var back = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                        button.MoveFocus(new TraversalRequest(back ? FocusNavigationDirection.Previous :
                            FocusNavigationDirection.Next));
                    }
                    e.Handled = true;
                }
                else if (e.Key is Key.Up or Key.Down or Key.Home or Key.End)
                {
                    int pos = Keyboard.FocusedElement is UIElement item ? items.Children.IndexOf(item) : selected;
                    var next = e.Key switch
                    {
                        Key.Home => 0,
                        Key.End => options.Length - 1,
                        Key.Up => (pos + options.Length - 1) % options.Length,
                        _ => (pos + 1) % options.Length
                    };
                    items.Children[next].Focus();
                    e.Handled = true;
                }
            };
            menu.Loaded += (_, _) => items.Children[selected].Focus();
            popup.IsOpen = true;
        }

        return button;
    }

    private Button SettingSwitch(string label, bool enabled, Action<bool> change)
    {
        var track = new Grid { Width = 50, Height = 28 };
        var pill = Box(50, 28, "#474A50", 14, Clear);
        var thumb = new Ellipse { Width = 20, Height = 20, Fill = B(White), Margin = new Thickness(4) };
        track.Children.Add(pill);
        track.Children.Add(thumb);

        Button button = null!;
        button = Btn(track, Toggle, 50, 44, bg: Clear, radius: 10);
        void Paint()
        {
            pill.Background = B(enabled ? Accent : "#474A50");
            thumb.Fill = B(enabled ? Ink : White);
            thumb.HorizontalAlignment = enabled ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            AutomationProperties.SetHelpText(button, T(enabled ? "s.on" : "s.off"));
        }
        void Toggle()
        {
            enabled = !enabled;
            Paint();
            change(enabled);
        }
        Paint();
        return button;
    }

    private Grid SettingLevel(string label, int value, int min, int max, string suffix, Action<int> change) =>
        SettingLevel(label, value, min, max, suffix, change, out _);

    private Grid SettingLevel(string label, int value, int min, int max, string suffix, Action<int> change, out Slider input)
    {
        var row = new Grid { Width = 320, Height = 46 };
        var number = Txt(value + suffix, 18, true);
        number.HorizontalAlignment = HorizontalAlignment.Right;
        number.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(number);
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = true,
            Width = 228,
            Height = 40
        };
        input = slider;
        AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_, e) =>
        {
            number.Text = (int)e.NewValue + suffix;
            change((int)e.NewValue);
        };
        var focus = Box(240, 46, Clear, 7, Clear);
        focus.BorderThickness = new Thickness(2);
        focus.Child = slider;
        slider.GotKeyboardFocus += (_, _) => focus.BorderBrush = B(Accent);
        slider.LostKeyboardFocus += (_, _) => focus.BorderBrush = B(Clear);
        Put(row, focus, 0, 0);
        return row;
    }

    // Front and plan views use the same matte material and a single identifying detail.
    private Grid DeviceIllustration()
    {
        const string rim = "#575A5E", metal = "#34373C", dark = "#0C0D10";
        var drawing = new Grid { Width = 228, Height = 144, IsHitTestVisible = false };

        void Part(string outline, string fill, string stroke = rim)
        {
            drawing.Children.Add(new System.Windows.Shapes.Path
            {
                Width = 228,
                Height = 144,
                Data = Geometry.Parse(outline),
                Fill = B(fill),
                Stroke = B(stroke),
                StrokeThickness = 1.1,
                StrokeLineJoin = PenLineJoin.Round
            });
        }

        switch (settingsTab)
        {
            case 0:
                // The monitor previews aspect ratio and night light without touching Windows.
                Put(drawing, Box(20, 25, metal, 1, rim), 104, 115);
                Put(drawing, Box(112, 5, metal, 2, rim), 58, 137);
                Put(drawing, Box(200, 118, dark, 3, rim), 14, 1);
                Part("M6,0.8 L14,3 V117 L6,112 Z M222,0.8 L214,3 V117 L222,112 Z", metal);
                double pixels = draftPc.Resolution == 0 ? 192 : 144;
                Put(drawing, CoverPrint("profile", pixels, 108), (228 - pixels) / 2, 5);
                if (draftPc.NightLight)
                    Put(drawing, Box(pixels, 108, "#45EF9134", 0, Clear), (228 - pixels) / 2, 5);
                Put(drawing, Box(4, 1.5, Accent, 1, Clear), 200, 115);
                break;
            case 1:
                Part("M114,6 C84,6 75,25 74,75 C72,116 88,138 114,138 C140,138 156,116 154,75 C153,25 144,6 114,6 Z", dark);
                Part("M114,6 V63 M75,56 Q114,72 153,56 M79,65 L80,84 M149,65 L148,84", Clear);
                Put(drawing, Box(12, 31, metal, 6, rim), 108, 23);
                Put(drawing, Box(4, 15, Accent, 2, Clear), 112, 29);
                break;
            case 2:
                Part("M49,85 V70 A65,65 0 0 1 179,70 V85 H169 V70 A55,55 0 0 0 59,70 V85 Z", dark);
                Part("M66,114 Q76,136 108,136", Clear);
                Put(drawing, Box(22, 7, metal, 3, rim), 99, 132);
                Put(drawing, Box(26, 46, metal, 10, rim), 42, 75);
                Put(drawing, Box(18, 60, dark, 8, rim), 63, 68);
                Put(drawing, Box(26, 46, metal, 10, rim), 160, 75);
                Put(drawing, Box(18, 60, dark, 8, rim), 147, 68);
                Put(drawing, Box(3, 10, Accent, 1, Clear), 53, 93);
                break;
            case 3:
                Put(drawing, Box(226, 92, dark, 7, rim), 1, 26);
                for (int row = 0; row < 5; row++)
                {
                    for (int col = 0; col < 14; col++)
                    {
                        bool space = row == 4 && col == 3;
                        var key = Box(space ? 100 : 13, 13, row == 0 && col == 0 ? Accent : metal, 2, Clear);
                        Put(drawing, key, 13 + 14.5 * col, 37 + row * 14.5);
                        if (space) col += 6;
                    }
                }
                break;
            case 4:
                var image = CoverPrint(draftPc.Cover, 222, 125);
                Round(image, 222, 125, 6);
                Put(drawing, image, 3, 10);
                break;
        }
        return drawing;
    }
}
