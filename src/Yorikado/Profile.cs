using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Yorikado;

partial class Shell
{
    private string? profileFocus;

    // Crop around the same subject in a wide banner and in a small cover preview.
    Border CoverPrint(string key, double width, double height)
    {
        var source = Art(key, width, height).Source;
        if (source == null) return Box(width, height);
        double aspect = width * source.Height / (height * source.Width);
        double w = Math.Min(1, aspect), h = Math.Min(1, 1 / aspect);
        (double x, double y) = key switch
        {
            "profile" => (.74, .36),
            "login" => (.64, .70),
            _ => (.78, .5)
        };
        var print = Layer(new ImageBrush(source)
        {
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewbox = new Rect(Math.Clamp(x - w / 2, 0, 1 - w), Math.Clamp(y - h / 2, 0, 1 - h), w, h),
            Stretch = Stretch.Fill
        });
        print.Width = width;
        print.Height = height;
        RenderOptions.SetBitmapScalingMode(print, BitmapScalingMode.HighQuality);
        return print;
    }

    FrameworkElement ProfileView()
    {
        var grid = new Grid();
        Put(grid, Txt(T("s.profile"), 38, true), 56, 14);
        var changeCover = Row(10, Icon("camera", 22, Muted), Txt(T("cover"), 18));
        var profileCoverButton = Btn(changeCover, EditCover, 216, 46, bg: Clear);
        AutomationProperties.SetName(profileCoverButton, T("cover"));
        Put(grid, profileCoverButton, 1400, 17);

        const double coverWidth = 1560, coverHeight = 244;
        bool portrait = session.Cover == "login";
        var landscape = CoverPrint(session.Cover, portrait ? 1120 : coverWidth, coverHeight);
        landscape.HorizontalAlignment = HorizontalAlignment.Right;
        landscape.OpacityMask = Fade(true, (portrait ? .055 : .32, Clear), (portrait ? .35 : .58, White), (1, White));
        var cover = GridOf(landscape);
        cover.Width = coverWidth;
        cover.Height = coverHeight;
        cover.Background = B(Panel);
        Round(cover, coverWidth, coverHeight, 10);
        Put(grid, cover, 56, 92);
        Put(cover, Avatar(150, false), 36, 47);

        var name = Txt(session.Name, 41, true);
        name.MaxWidth = 334;
        name.ToolTip = session.Name;
        var profileNameButton = Btn(Icon("edit", 21, Muted), EditName, 44, 44, tip: T("rename"), bg: Clear);
        Put(cover, Row(8, name, profileNameButton), 214, 39);

        double value = Math.Clamp((double)catalog.Xp / Math.Max(1, catalog.NextLevel), 0, 1);
        Put(cover, Txt($"{T("level")} {catalog.Level}", 19, true), 216, 112);
        var percent = Txt($"{value * 100:0}%", 18, true);
        percent.Width = 86;
        percent.TextAlignment = TextAlignment.Right;
        Put(cover, percent, 456, 112);
        Put(cover, Box(326, 5, "#404247", 2, Clear), 216, 150);
        Put(cover, Box(326 * value, 5, Accent, 2, Clear), 216, 150);
        var culture = CultureInfo.GetCultureInfo(locale == "ru" ? "ru-RU" : "en-US");
        var xp = $"{catalog.Xp.ToString("N0", culture)} / {catalog.NextLevel.ToString("N0", culture)} XP";
        Put(cover, Txt(xp, 17, false, Muted), 216, 168);

        Put(grid, Txt(T("top"), 26, true), 56, 380);
        Put(grid, Txt(T("visits"), 26, true), 1082, 380);
        Put(grid, MostPlayed(), 56, 438);
        Put(grid, RecentVisits(), 1082, 438);
        if (profileFocus != null)
        {
            FocusLater(profileFocus == nameof(EditName) ? profileNameButton : profileCoverButton);
            profileFocus = null;
        }
        return grid;
    }

    private FrameworkElement MostPlayed()
    {
        var games = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var game in catalog.Games.OrderByDescending(g => g.Hours).Take(3))
        {
            var card = new Grid { Width = 306, Height = 276 };
            var poster = Poster(game, 306, 215);
            Put(card, poster, 0, 0);
            var title = Txt(game.Name, 21, true);
            title.MaxWidth = 207;
            Put(card, title, 0, 231);
            var duration = Txt($"{game.Hours} {T("hours")}", 18, false, Muted);
            duration.Width = 94;
            duration.TextAlignment = TextAlignment.Right;
            Put(card, duration, 212, 233);

            var play = Btn(card, () =>
            {
                previewOrigin = null;
                featured = game.Id;
                Go(Page.Home);
            }, 306, 276, bg: Clear);
            WirePoster(play, poster);
            AutomationProperties.SetName(play, $"{game.Name}, {duration.Text}");
            if (games.Children.Count > 0) play.Margin = new Thickness(20, 0, 0, 0);
            games.Children.Add(play);
        }
        return games;
    }

    private FrameworkElement RecentVisits()
    {
        var visits = new Grid { Width = 534, Height = 271 };
        int offset = 0;
        foreach (var visit in catalog.Visits.Take(3))
        {
            string date = locale == "ru" ? $"{visit.Day} {T("december")}" : $"{T("december")} {visit.Day}";
            var row = new Grid { Width = 534, Height = 90 };
            var duration = Txt($"{visit.Minutes / 60} {T("hours")} {visit.Minutes % 60:00} {T("minutes")}", 19);
            duration.HorizontalAlignment = HorizontalAlignment.Right;
            row.Children.Add(duration);
            Put(row, Icon("calendar", 22, Muted), 0, 34);
            Put(row, Txt(date, 19, true), 39, 31);
            Put(row, Txt($"{T("pc")} {visit.Pc}", 19, false, Muted), 246, 31);
            Put(row, Box(534, 1, Line, 0, Clear), 0, 0);
            Put(visits, row, 0, offset);
            offset += 90;
        }
        if (offset > 0) Put(visits, Box(534, 1, Line, 0, Clear), 0, offset);
        return visits;
    }

    void EditName()
    {
        var card = Box(564, 254, Panel, 14, Line);
        var inner = new Grid();
        card.Child = inner;
        Put(inner, Txt(T("rename"), 27, true), 30, 25);
        var name = Input(session.Name, 32);
        name.FontSize = 20;
        AutomationProperties.SetName(name, T("name"));
        var field = Box(502, 54, Base, 7, Line);
        name.Margin = new Thickness(12, 0, 12, 0);
        name.GotKeyboardFocus += (_, _) => field.BorderBrush = B(Accent);
        name.LostKeyboardFocus += (_, _) => field.BorderBrush = B(Line);
        field.Child = name;
        Put(inner, field, 30, 87);

        void Save()
        {
            if (string.IsNullOrWhiteSpace(name.Text)) return;
            session.Name = name.Text.Trim();
            CloseModal();
            profileFocus = nameof(EditName);
            Refresh();
        }

        var save = Btn(T("save"), Save, 164, 48, true);
        name.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(name.Text);
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (!e.IsRepeat) Save();
        };
        Put(inner, Btn(T("cancel"), CloseModal, 136, 48, bg: Clear), 220, 175);
        Put(inner, save, 368, 175);
        Modal(card);
        name.SelectAll();
        FocusLater(name);
    }

    void EditCover()
    {
        var box = Box(844, 378, Panel, 14, Line);
        var grid = new Grid();
        box.Child = grid;
        Put(grid, Txt(T("cover"), 27, true), 30, 25);
        string[] labels = T("covers").Split('|');
        var selected = session.Cover;
        var borders = new Border[SettingsCovers.Length];

        void Select(string key)
        {
            selected = key;
            for (var i = 0; i < borders.Length; i++)
                borders[i].BorderBrush = B(SettingsCovers[i] == key ? Accent : Clear);
        }

        for (var i = 0; i < SettingsCovers.Length; i++)
        {
            var key = SettingsCovers[i];
            var image = CoverPrint(key, 240, 142);
            Round(image, 240, 142, 6);
            var border = Box(250, 152, Clear, 10, Clear);
            border.BorderThickness = new Thickness(2);
            border.Child = image;
            borders[i] = border;
            var choose = Btn(border, () => Select(key), 250, 152, bg: Clear);
            AutomationProperties.SetName(choose, labels[i]);
            Put(grid, choose, 30 + i * 266, 85);
            Put(grid, Txt(labels[i], 17, false, Muted), 35 + i * 266, 245);
        }

        Select(selected);
        Put(grid, Btn(T("cancel"), CloseModal, 136, 48, bg: Clear), 500, 298);
        Put(grid, Btn(T("save"), () =>
        {
            session.Cover = selected;
            CloseModal();
            profileFocus = nameof(EditCover);
            Refresh();
        }, 164, 48, true), 648, 298);
        Modal(box);
    }
}
