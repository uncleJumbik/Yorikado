using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Yorikado.Core;

namespace Yorikado;

partial class Shell
{
    string Station => T("pc") + " " + (station?.StationId ?? DemoData.Station);

    FrameworkElement Brand()
    {
        var title = Txt("Yorikado", 27, true);
        title.FontWeight = FontWeights.ExtraBold;
        var mark = Row(10, Mark(41), title);
        return session.SignedIn ? Btn(mark, () => Go(Page.Home), 185, 56, tip: T("home"), bg: Clear) : mark;
    }

    FrameworkElement StationBadge()
    {
        var dot = Box(8, 8, "#86D4A8", 4, Clear);
        var label = Txt(Station, 19, true);
        if (station != null)
        {
            stationDot = dot;
            AutomationProperties.SetAutomationId(label, "station.id");
        }
        return Row(10, dot, label);
    }

    FrameworkElement Avatar(double size, bool active)
    {
        var art = Art("avatar", size - 4, size - 4);
        Round(art, size - 4, size - 4, size / 2);
        var ring = Box(size, size, Clear, size / 2, active ? Accent : Clear);
        ring.BorderThickness = new Thickness(2);
        ring.Child = art;
        return ring;
    }

    sealed record NavUnderline(Page Route, string Language, double Left, double Width)
    {
        public ScaleTransform Scale { get; } = new(1, 1);
        public TranslateTransform Offset { get; } = new(0, 0);
    }

    NavUnderline? navUnderline;

    void ResetNavUnderline() => navUnderline = null;

    FrameworkElement TabUnderline(double left, double width)
    {
        var current = new NavUnderline(page, locale, left, width);
        if (MotionEnabled && navUnderline is { } previous && previous.Language == locale)
        {
            if (previous.Route != page)
            {
                // Sample the displayed edges so a second click can reverse the trip mid-flight.
                double startX = previous.Left + previous.Offset.X;
                double startWidth = previous.Width * previous.Scale.ScaleX;
                Tween(current.Offset, TranslateTransform.XProperty, startX - left, 0, 180);
                Tween(current.Scale, ScaleTransform.ScaleXProperty, startWidth / width, 1, 180);
            }
            else if (previous.Left == left && previous.Width == width)
            {
                // A same-page refresh keeps any running clocks without restarting them.
                current = previous;
            }
        }
        navUnderline = current;
        var line = Box(width, 3, Accent, 1, Clear);
        line.IsHitTestVisible = false;
        line.RenderTransform = new TransformGroup { Children = { current.Scale, current.Offset } };
        return line;
    }

    Grid Header()
    {
        var header = new Grid { Width = 1672, Height = 84 };
        Put(header, Brand(), 47, 14);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        const double tabsLeft = 274;
        double slotLeft = tabsLeft, activeLeft = 0, activeWidth = 0;
        foreach (var (route, key) in new[] { (Page.Home, "home"), (Page.Library, "games"), (Page.Apps, "apps"), (Page.Bar, "bar") })
        {
            if (station != null && route == Page.Bar) continue;
            bool active = route == page;
            var text = Txt(T(key), 20, true, active ? White : Muted);
            text.Measure(new Size(double.PositiveInfinity, 52));
            double width = Math.Ceiling(text.DesiredSize.Width);
            var slot = new Grid { Width = width + 44, Height = 84 };
            var tab = Btn(text, () => Go(route), width + 32, 48, bg: Clear);
            if (station != null && route == Page.Apps) AutomationProperties.SetAutomationId(tab, "station.apps");
            slot.Children.Add(tab);
            if (active)
            {
                activeLeft = slotLeft + (slot.Width - width) / 2;
                activeWidth = width;
            }
            slotLeft += slot.Width;
            tabs.Children.Add(slot);
        }
        Put(header, tabs, tabsLeft, 0);
        if (activeWidth > 0) Put(header, TabUnderline(activeLeft, activeWidth), activeLeft, 81);
        else ResetNavUnderline();
        var binding = Box(66, 27, Panel, 5);
        var keyHint = Txt("Ctrl F", 15, true, Muted);
        keyHint.HorizontalAlignment = HorizontalAlignment.Center;
        binding.Child = keyHint;
        Put(header, Btn(Row(12, Icon("search", 25), binding), () => Go(Page.Library, search: true), 129, 46, tip: T("search"), bg: Clear), 1170, 19);
        Put(header, Box(1, 30, Line, 0, Clear), 1317, 27);
        var name = Txt(session.Name, 19, true);
        name.MaxWidth = 112;
        if (station == null)
            Put(header, Btn(Row(12, Avatar(46, page == Page.Profile), name), () => Go(Page.Profile), 172, 58, tip: session.Name, bg: Clear), 1335, 13);
        else Put(header, Row(12, Avatar(46, false), name), 1351, 19);
        Put(header, Box(1, 30, Line, 0, Clear), 1521, 27);
        Put(header, StationBadge(), 1550, 29);
        return header;
    }

    Grid Dock()
    {
        var dock = new Grid { Width = stage.Width, Height = 84, Background = B("#17181B") };
        Put(dock, Box(stage.Width, 1, Line, 0, Clear), 0, 0);
        var inner = new Grid { Width = 1672, Height = 84 };
        dock.Children.Add(inner);
        Put(inner, Icon("clock", 31, Accent), 56, 27);
        Put(inner, Txt(T("left"), 16, false, Muted), 104, 13);
        clockText = Txt(TimeText(session.Seconds), 24, true);
        Typography.SetNumeralAlignment(clockText, FontNumeralAlignment.Tabular);
        Put(inner, clockText, 103, 33);
        Put(inner, Box(1, 38, Line, 0, Clear), 246, 23);
        if (station != null)
        {
            AddStationDock(inner);
            return dock;
        }
        Put(inner, Icon("wallet", 30, Muted), 278, 27);
        Put(inner, Txt(T("c.balance"), 16, false, Muted), 324, 13);
        Put(inner, Txt(Money(session.Balance), 24, true), 323, 33);
        var extend = Btn(Row(10, Icon("plus", 20), Txt(T("extend"), 18, true)), ShowExtension, 158, 44, bg: "#26282D");
        AutomationProperties.SetName(extend, T("extend"));
        Put(inner, Outline(extend, "#3D4046"), 440, 20);
        Put(inner, Support(), 1141, 17);
        Put(inner, Box(1, 32, Line, 0, Clear), 1383, 26);
        Put(inner, VolumeButton(), 1413, 17);
        Put(inner, Btn(Icon("gear", 27, page == Page.Settings ? Accent : White), () => Go(Page.Settings), 50, 50, tip: T("settings"), bg: Clear), 1495, 17);
        Put(inner, Btn(Icon("exit", 26), AskLogout, 50, 50, tip: T("exit"), bg: Clear), 1577, 17);
        return dock;
    }

    void LoginChrome(double split)
    {
        ResetNavUnderline();
        Put(pageSurface, Brand(), 55, 37);
        clockText = Txt(visual ? "21:45" : DateTime.Now.ToString("HH:mm"), 20, true);
        Put(pageSurface, clockText, split - 113, 44);
        Put(pageSurface, Box(1, 24, Line, 0, Clear), split - 139, 46);
        Put(pageSurface, StationBadge(), split - 229, 45);
        if (station == null) Put(pageSurface, Support(), 39, 849 + extraY);
        Put(pageSurface, VolumeButton(), split - 221, 849 + extraY);
        Put(pageSurface, Box(1, 26, Line, 0, Clear), split - 152, 861 + extraY);
        Put(pageSurface, Btn(Row(10, Icon("globe", 23), Txt(locale.ToUpperInvariant(), 18, true)),
            () => { SetLocale(locale == "ru" ? "en" : "ru"); Refresh(); }, 92, 50, tip: T("language"), bg: Clear), split - 131, 849 + extraY);
    }

    Button Support() => Btn(Row(12, Icon("headset", 26), Txt(T("help"), 18, true)), () =>
        Dialog(T("call"), T("callDescription") + " " + Station + "?",
            (T("confirmCall"), () => { session.CallAdmin(); Toast(T("requested")); }
    ),
            (T("cancel"), () => { }
    )), 217, 50, tip: T("help"), bg: Clear);

    void AskLogout() => Dialog(T("logout"), T("logoutInfo"), (T("exit"), Logout), (T("cancel"), () => { }));

    Button VolumeButton() => Btn(Icon(volume == 0 ? "mute" : "volume", 27), VolumePanel, 50, 50, tip: T("volume"), bg: Clear);

    void VolumePanel()
    {
        var box = Box(418, 80);
        var grid = new Grid();
        box.Child = grid;
        Button? mute = null;
        var level = SettingLevel(T("volume"), volume, 0, 100, "%", value =>
        {
            volume = value;
            if (mute != null) mute.Content = Icon(volume == 0 ? "mute" : "volume", 25);
        }, out var slider);
        mute = Btn(Icon(volume == 0 ? "mute" : "volume", 25), () =>
        {
            if (volume != 0) { beforeMute = volume; slider.Value = 0; }
            else slider.Value = beforeMute;
        }, 46, 46, tip: T("mute"), bg: Clear);
        Put(grid, mute, 12, 16);
        Put(grid, level, 74, 16);
        box.HorizontalAlignment = HorizontalAlignment.Left;
        box.VerticalAlignment = VerticalAlignment.Bottom;
        box.Margin = new Thickness(session.SignedIn ? 1198 + extraX / 2 : 215 + extraX * .4, 0, 0, 106);
        Modal(box);
        pageSurface.Effect = null;
        modalLayer.Background = Brushes.Transparent;
        modalLayer.MouseDown += DismissVolume;
        modalClosed = () => { modalLayer.MouseDown -= DismissVolume; Refresh(); };
        FocusLater(slider);
    }

    void DismissVolume(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == modalLayer) { CloseModal(); e.Handled = true; }
    }
}
