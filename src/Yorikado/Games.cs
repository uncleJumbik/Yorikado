using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using Yorikado.Core;

namespace Yorikado;

partial class Shell
{
    string featured = "kirisame";
    string? previewOrigin;
    LibraryViewModel library = new();
    TextBox? searchField;
    Button? selectedGameButton;
    string? lastLaunch;
    long launchAt;
    Game Featured => catalog.Games.FirstOrDefault(g => g.Id == featured) ?? catalog.Games.First();

    // All keyboard, pointer and UI Automation actions converge here.
    async void Launch(string id, string name, bool game = true)
    {
        if (session.Expired || !session.SignedIn || confirmingLaunch) return;
        long now = Environment.TickCount64;
        if (lastLaunch == id && now - launchAt < 1300) return;
        launchAt = now; lastLaunch = id;
        try
        {
            if (station != null)
            {
                if (!await LaunchOnStationAsync(id, name)) return;
            }
            else if (!launcher.TryLaunch(id)) Toast(T("demoLaunch") + name);
            if (game)
            {
                previewOrigin = null;
                featured = id;
                session.RecordLaunch(id);
                if (page == Page.Home) Refresh();
            }
        }
        catch (OperationCanceledException) when (stationLifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
            or System.IO.IOException or UnauthorizedAccessException)
        {
            Toast(T(station == null ? "launchError" : "station.unavailable"));
        }
    }

    async Task<bool> LaunchOnStationAsync(string id, string name)
    {
        if (station == null || stationLaunchers == null || !station.IsFresh ||
            displayedVisit is not Guid visit || station.State?.SessionId != visit ||
            station.State.Status != "active" || HasModal || !IsVisible) return false;
        var availability = stationLaunchers.Status(id);
        if (availability != LaunchAvailability.Ready)
        {
            Toast(name + " · " + UnavailableText(availability));
            return false;
        }
        confirmingLaunch = true;
        var originPage = page;
        try
        {
            // The one-second background poll may still describe a visit the operator just ended.
            var confirmed = await station.ConfirmActiveVisitAsync(visit, stationLifetime.Token);
            if (stationLifetime.IsCancellationRequested) return false;
            ApplyStationState();
            if (!confirmed || displayedVisit != visit || !session.SignedIn || page != originPage ||
                !IsVisible || HasModal) return false;
            var path = stationLaunchers.Resolve(id);
            if (path == null)
            {
                Refresh();
                Toast(name + " · " + UnavailableText(stationLaunchers.Status(id)));
                return false;
            }
            if (!station.IsFresh || station.RemainingSeconds <= 0) return false;
            if (!LocalLauncher.Start(path))
            {
                Toast(T("station.unavailable"));
                return false;
            }
            Toast(T("station.opening") + name);
            return true;
        }
        finally { confirmingLaunch = false; }
    }

    string UnavailableText(LaunchAvailability status) =>
        T(status == LaunchAvailability.Missing ? "station.notInstalled" : "station.unavailable");

    Button PlayAction(Game game, bool compact)
    {
        var availability = stationLaunchers?.Status(game.Id) ?? LaunchAvailability.Ready;
        if (availability != LaunchAvailability.Ready)
        {
            var label = UnavailableText(availability);
            var disabled = Btn(Txt(label, compact ? 15 : 19, true, Muted), () => { },
                compact ? 174 : 200, compact ? 42 : 56, bg: "#F0202226");
            disabled.IsEnabled = false;
            disabled.Opacity = 1;
            AutomationProperties.SetName(disabled, game.Name + " · " + label);
            return disabled;
        }
        if (compact)
            return Btn(Icon("play", 20, Ink), () => Launch(game.Id, game.Name),
                48, 42, true, T("play") + " · " + game.Name);
        var play = Btn(Row(12, Icon("play", 20, Ink), Txt(T("play"), 21, true, Ink)),
            () => Launch(game.Id, game.Name), 200, 56, true);
        AutomationProperties.SetName(play, T("play"));
        return play;
    }

    const double CardWidth = 245, CardPitch = 263;

    Border Poster(Game game, double w, double h, bool selected = false)
    {
        var frame = Box(w, h, Panel, 8, Clear);
        frame.Background = new ImageBrush(Art(game.Id, w, h).Source) { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(frame, BitmapScalingMode.HighQuality);
        SelectPoster(frame, selected);
        return frame;
    }

    static void SelectPoster(Border frame, bool selected)
    {
        frame.BorderThickness = new Thickness(selected ? 3 : 0);
        frame.BorderBrush = B(selected ? Accent : Clear);
    }

    Action<Game>? switchFeature;

    void ClearPreview()
    {
        if (previewOrigin == null) return;
        featured = previewOrigin;
        previewOrigin = null;
        switchFeature?.Invoke(Featured);
    }

    Button FavoriteButton(Game game, bool banner, Action changed)
    {
        double size = banner ? 25 : 21;
        Button button = null!;
        button = Btn("", Toggle, banner ? 56 : 36, banner ? 56 : 38,
            bg: banner ? "#BE222326" : Clear);
        Paint(false);
        return banner ? Outline(button, "#525358") : button;

        void Toggle()
        {
            if (!session.Favorites.Add(game.Id)) session.Favorites.Remove(game.Id);
            Paint(true);
            changed();
        }

        void Paint(bool animate)
        {
            bool liked = session.Favorites.Contains(game.Id);
            var icon = Icon(liked ? "filledheart" : "heart", size, liked ? Accent : banner ? White : Muted);
            var label = T(liked ? "removeFav" : "addFav") + (banner ? "" : " · " + game.Name);
            button.Content = icon;
            button.ToolTip = label;
            AutomationProperties.SetName(button, label);
            if (animate && liked) AccentFavorite(icon);
        }
    }

    string Genre(Game game) => T(game.Category == "shooters" ? "shooter" : game.Category);

    void DrawFeature(Game game, Grid artwork, Grid controls, Action changed)
    {
        double height = artwork.Height, width = artwork.Width;
        bool switching = artwork.Children.Count > 0;
        controls.Children.Clear();
        string banner = game.Id + "-wide";
        bool custom = CustomArt(banner) != null;
        bool original = custom || game.Id == "kirisame";
        double artWidth = original ? width : 940;
        var art = Layer(new ImageBrush(Art(custom ? banner : original ? "hero" : game.Id, artWidth, height).Source)
        {
            Stretch = Stretch.UniformToFill,
            AlignmentY = original ? AlignmentY.Top : AlignmentY.Center
        });
        art.Width = artWidth;
        art.HorizontalAlignment = HorizontalAlignment.Right;
        RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
        if (custom) art.OpacityMask = Fade(true, (.24, "#22FFFFFF"), (.55, White));
        else if (!original) art.OpacityMask = Fade(true, (0, Clear), (.31, White));
        else if (height > 520) art.OpacityMask = Fade(true, (.25, "#55FFFFFF"), (.49, White));
        var print = GridOf(art);
        print.Background = B("#0C0D0F");
        ChangeArtwork(artwork, print);
        double top = (height - 215) / 2;
        FrameworkElement title = game.Id == "kirisame" && game.Name == "Kirisame" ? KirisameTitle(408) :
            new Viewbox { Child = Txt(game.Name, 74, true), MaxWidth = 532, Height = 91, Stretch = Stretch.Uniform };
        AutomationProperties.SetName(title, game.Name);
        Put(controls, title, 60, top - (title is Viewbox ? 12 : 0));
        var metadata = Row(14, Txt(Genre(game), 19, true, "#DFDCD5"), Box(4, 4, "#A09D97", 2, Clear),
            Txt(string.Format(T("timePlayed"), game.Hours), 19, false, "#DFDCD5"));
        Put(controls, metadata, 63, top + 92);
        var play = PlayAction(game, false);
        Put(controls, play, 62, top + 159);
        Put(controls, FavoriteButton(game, true, changed), 276, top + 159);
        if (switching)
        {
            AnimateIn(title, 160, x: 6, y: 0);
            AnimateIn(metadata, 160, x: 6, y: 0);
        }
        if (previewOrigin != null)
        {
            var back = Btn(Row(9, Icon("back", 18, Muted), Txt(T("returnPoster"), 16, true, Muted)),
                ClearPreview, 164, 40, bg: Clear);
            AutomationProperties.SetName(back, T("returnPoster"));
            Put(controls, back, 37, 20);
        }
    }

    FrameworkElement HomeView()
    {
        var grid = new Grid();
        double artHeight = 162 + Math.Min(extraY * .38, 83);
        double heroHeight = 419 + extraY - (artHeight - 162);
        double recentTop = heroHeight + 102;
        var artwork = new Grid { Width = 1560, Height = heroHeight, IsHitTestVisible = false };
        Round(artwork, 1560, heroHeight, 11);
        Put(grid, artwork, 56, 16);
        var controls = new Grid { Width = 1560, Height = heroHeight };
        Put(grid, controls, 56, 16);
        Put(grid, Txt(T("recent"), 27, true), 56, recentTop - 58);
        var all = Btn(Row(11, Txt(T("allGames"), 18, true, Muted), Icon("arrow", 21, Muted)),
            () => Go(Page.Library), 144, 43, bg: Clear);
        AutomationProperties.SetName(all, T("allGames"));
        Put(grid, all, 1488, recentTop - 60);
        var ids = session.Recent.Concat(catalog.Games.Select(g => g.Id)).Distinct();
        var recentCards = new List<(Game Game, Button Button, Border Cover, Action PaintHeart)>();
        void Show(Game game)
        {
            foreach (var card in recentCards) SelectPoster(card.Cover, card.Game.Id == game.Id);
            DrawFeature(game, artwork, controls, () =>
            {
                foreach (var card in recentCards)
                    if (card.Game.Id == game.Id) card.PaintHeart();
            });
        }
        switchFeature = Show;
        Show(Featured);

        foreach (var game in ids.Select(id => catalog.Games.FirstOrDefault(g => g.Id == id)).OfType<Game>().Take(6))
        {
            var tile = new Grid { Width = CardWidth, Height = artHeight + 46 };
            var cover = Poster(game, CardWidth, artHeight, game.Id == Featured.Id);
            Put(tile, cover, 0, 0);
            var name = Txt(game.Name, 20, true);
            Put(tile, name, 0, artHeight + 11);
            var heart = Icon("filledheart", 18, Accent);
            Put(tile, heart, CardWidth - 19, artHeight + 17);
            void PaintHeart()
            {
                bool liked = session.Favorites.Contains(game.Id);
                name.MaxWidth = CardWidth - (liked ? 33 : 0);
                heart.Visibility = liked ? Visibility.Visible : Visibility.Collapsed;
            }
            PaintHeart();
            var choose = Btn(tile, () =>
            {
                if (Featured.Id != game.Id)
                {
                    previewOrigin ??= Featured.Id;
                    featured = game.Id;
                    if (previewOrigin == featured) previewOrigin = null;
                    Show(game);
                }
                if (InputManager.Current.MostRecentInputDevice is KeyboardDevice)
                    FocusLater(controls.Children.OfType<Button>().First());
            }, CardWidth, artHeight + 46, bg: Clear);
            WirePoster(choose, cover);
            AutomationProperties.SetAutomationId(choose, "recent." + game.Id);
            AutomationProperties.SetName(choose, game.Name);
            int position = recentCards.Count;
            choose.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Left or Key.Right)) return;
                e.Handled = true;
                int next = Math.Clamp(position + (e.Key == Key.Left ? -1 : 1), 0, recentCards.Count - 1);
                recentCards[next].Button.Focus();
            };
            recentCards.Add((game, choose, cover, PaintHeart));
            Put(grid, choose, 56 + CardPitch * position, recentTop);
        }
        return grid;
    }

    void SortGames()
    {
        var options = T("sorts").Split('|');
        var box = Box(305, options.Length * 48 + 18, Panel, 10, "#3D4046");
        var list = new StackPanel { Margin = new Thickness(8) };
        box.Child = list;
        box.HorizontalAlignment = HorizontalAlignment.Left;
        box.VerticalAlignment = VerticalAlignment.Top;
        box.Margin = new Thickness(1311 + extraX / 2, 170 + extraY / 2, 0, 0);
        for (int i = 0; i < options.Length; i++)
        {
            int index = i;
            bool current = i == library.Sort;
            var content = new Grid { Width = 286, Height = 46 };
            Put(content, Txt(options[i], 18, current, current ? Accent : White), 13, 10);
            if (current) Put(content, Icon("check", 20, Accent), 250, 13);
            var option = Btn(content, () =>
            {
                library.Sort = index;
                library.Offset = 0;
                CloseModal();
                Refresh();
                FocusLater(selectedGameButton);
            }, 287, 48, bg: Clear);
            AutomationProperties.SetName(option, options[i]);
            list.Children.Add(option);
        }
        Modal(box);
        pageSurface.Effect = null;
        modalLayer.Background = Brushes.Transparent;
        void Dismiss(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource == modalLayer) { CloseModal(); e.Handled = true; }
        }
        modalLayer.MouseDown += Dismiss;
        modalClosed = () => modalLayer.MouseDown -= Dismiss;
        FocusLater((Button)list.Children[library.Sort]);
    }

    FrameworkElement LibraryView()
    {
        var grid = new Grid();
        Put(grid, Txt(T("library"), 38, true), 56, 14);
        var filters = new StackPanel { Orientation = Orientation.Horizontal };
        Put(grid, filters, 337, 18);
        var search = Box(312, 48, Panel, 8);
        var field = Input(library.Search, 80);
        field.FontSize = 19;
        field.Width = 256; field.Height = 45;
        searchField = field;
        var hint = Txt(T("search"), 19, false, Muted);
        hint.IsHitTestVisible = false;
        var searchInner = GridOf();
        Put(searchInner, Icon("search", 23, Muted), 15, 11);
        Put(searchInner, hint, 52, 10);
        Put(searchInner, field, 46, 0);
        search.Child = searchInner;
        Put(grid, search, 1244, 18);
        AutomationProperties.SetName(field, T("search"));
        field.GotKeyboardFocus += (_, _) => search.BorderBrush = B(Accent);
        field.LostKeyboardFocus += (_, _) => search.BorderBrush = B(Line);
        Put(grid, Outline(Btn(Icon("sort", 24, library.Sort == 0 ? White : Accent),
            SortGames, 48, 48, tip: T("sort"))), 1568, 18);
        var viewport = new ScrollViewer
        {
            Width = 1598,
            Height = 656,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false
        };
        Put(grid, viewport, 47, 80);
        viewport.ScrollChanged += (_, e) => library.Offset = e.VerticalOffset;
        void Populate(bool focus = false)
        {
            hint.Visibility = field.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var games = library.Filter(catalog, session);
            selectedGameButton = null;
            if (games.Length == 0)
            {
                var empty = new StackPanel { Margin = new(0, 220, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
                var msg = Txt(T("notFound"), 28, true); msg.HorizontalAlignment = HorizontalAlignment.Center;
                empty.Children.Add(msg);
                var reset = Btn(T("reset"), () => { library = new(); Refresh(); FocusLater(searchField); }, 315, 54, true);
                reset.Margin = new(0, 25, 0, 0);
                empty.Children.Add(reset);
                viewport.Content = empty;
                return;
            }
            if (!games.Any(g => g.Id == library.Selected)) library.Selected = games[0].Id;
            var covers = new UniformGrid
            {
                Columns = 6,
                Width = 6 * CardPitch,
                Height = 327 * Math.Ceiling(games.Length / 6d),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            var items = new List<(Button Card, Border Cover, Button Play)>(games.Length);
            int selected = Array.FindIndex(games, game => game.Id == library.Selected);
            void Select(int index, bool keyboard)
            {
                if (index < 0 || index >= items.Count) return;
                if (selected != index)
                {
                    var previous = items[selected];
                    previous.Play.Visibility = Visibility.Collapsed;
                    SelectPoster(previous.Cover, false);
                    selected = index;
                    library.Selected = games[index].Id;
                    var current = items[index];
                    selectedGameButton = current.Card;
                    SelectPoster(current.Cover, true);
                    current.Play.Visibility = Visibility.Visible;
                    AnimateIn(current.Play, 115, y: 3, opacity: .5);
                }
                if (keyboard) items[index].Card.Focus();
            }

            foreach (var game in games)
            {
                int index = items.Count;
                bool active = index == selected;
                var tile = new Grid { Width = CardWidth, Height = 309, Background = Brushes.Transparent };
                var face = new Grid { Width = CardWidth, Height = 309 };
                var poster = Poster(game, CardWidth, 257, active);
                Put(face, poster, 0, 0);
                var name = Txt(game.Name, 20, true);
                name.Width = CardWidth - 42;
                Put(face, name, 0, 269);
                var button = Btn(face, () => Select(index, false), CardWidth, 309, bg: Clear);
                WirePoster(button, poster, tile);
                AutomationProperties.SetName(button, game.Name);
                AutomationProperties.SetAutomationId(button, "game." + game.Id);
                button.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount == 2) { e.Handled = true; Launch(game.Id, game.Name); }
                };
                button.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter) { e.Handled = true; Launch(game.Id, game.Name); return; }
                    int shift = e.Key switch { Key.Left => -1, Key.Right => 1, Key.Down => 6, Key.Up => -6, _ => 0 };
                    if (shift == 0) return;
                    e.Handled = true;
                    Select(index + shift, true);
                };
                Put(tile, button, 0, 0);
                var launch = PlayAction(game, true);
                launch.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                Put(tile, launch, CardWidth - launch.Width - 15, 200);
                var like = FavoriteButton(game, false, () =>
                {
                    if (library.Category == "favorites") Populate(true);
                });
                Put(tile, like, CardWidth - 32, 263);
                items.Add((button, poster, launch));
                covers.Children.Add(tile);
                if (active) selectedGameButton = button;
            }
            double offset = library.Offset;
            viewport.Content = covers;
            viewport.ScrollToVerticalOffset(offset);
            if (focus) FocusLater(selectedGameButton);
        }
        void Tabs(bool focus)
        {
            filters.Children.Clear();
            foreach (string key in new[] { "all", "favorites", "shooters", "moba", "racing", "adventure" })
            {
                bool active = key == library.Category;
                var label = Txt(T(key), 20, true, active ? Accent : Muted);
                var rule = Box(double.NaN, 2, active ? Accent : Clear, 0, Clear);
                rule.VerticalAlignment = VerticalAlignment.Bottom;
                var tab = GridOf(label, rule);
                tab.Height = 45;
                var chip = Btn(tab, () =>
                {
                    if (library.Category == key) return;
                    library.Category = key; library.Offset = 0; Tabs(true); Populate();
                    AnimateIn(viewport, 135, y: 4, opacity: .5);
                }, double.NaN, 46, bg: Clear);
                chip.Margin = new(0, 0, 34, 0);
                chip.MinWidth = 44;
                AutomationProperties.SetName(chip, T(key));
                filters.Children.Add(chip);
                if (focus && active) FocusLater(chip);
            }
        }
        Tabs(false);
        field.TextChanged += (_, _) => { library.Search = field.Text; library.Offset = 0; Populate(); };
        field.PreviewKeyDown += (_, e) => { if (e.Key is Key.Down or Key.Enter) { e.Handled = true; FocusLater(selectedGameButton); } };
        Populate();
        return grid;
    }

    FrameworkElement AppsView()
    {
        var grid = new Grid();
        Put(grid, Txt(T("apps"), 38, true), 56, 14);
        if (stationLaunchers?.Invalid == true)
            Put(grid, Txt(T("station.invalidList"), 18, false, Danger), 56, 67);
        var print = Box(694, 630, Panel, 10, Clear);
        print.Background = new ImageBrush(Art("clouds", 694, 630).Source)
        {
            Stretch = Stretch.UniformToFill,
            AlignmentX = AlignmentX.Right
        };
        RenderOptions.SetBitmapScalingMode(print, BitmapScalingMode.HighQuality);
        Put(grid, print, 922, 92);
        var apps = new StackPanel { Width = 810 };
        foreach (string name in catalog.Apps)
        {
            string id = name.ToLowerInvariant();
            (string color, string category) = id switch
            {
                "discord" => ("#97A2FF", "voiceChat"),
                "steam" => ("#9BC7F7", "gameStore"),
                "telegram" => ("#65C6FF", "messenger"),
                "chrome" => ("#8FD2A6", "browser"),
                _ => (White, "app")
            };
            var row = new Grid { Width = 810, Height = 123 };
            Put(row, Icon(Glyphs.ContainsKey(id) ? id : "apps", 48, color), 20, 38);
            var text = Txt(name, 24, true);
            text.MaxWidth = 488;
            Put(row, text, 98, 29);
            Put(row, Txt(T(category), 18, false, Muted), 98, 67);
            var availability = stationLaunchers?.Status(id) ?? LaunchAvailability.Ready;
            var b = Btn(row, () => Launch(id, name, false), 810, 123, bg: Clear);
            AutomationProperties.SetAutomationId(b, "app." + id);
            if (availability == LaunchAvailability.Ready)
            {
                Put(row, Row(12, Txt(T("appStart"), 18, true), Icon("arrow", 21)), 650, 50);
                AutomationProperties.SetName(b, name);
            }
            else
            {
                string status = UnavailableText(availability);
                var caption = Txt(status, 18, false, Muted);
                caption.Width = 256;
                caption.TextAlignment = TextAlignment.Right;
                Put(row, caption, 499, 50);
                b.IsEnabled = false;
                b.Opacity = .86;
                AutomationProperties.SetName(b, name + " · " + status);
            }
            apps.Children.Add(Box(810, 1, Line, 0, Clear));
            apps.Children.Add(b);
        }
        apps.Children.Add(Box(810, 1, Line, 0, Clear));
        var viewport = new ScrollViewer
        {
            Width = 842,
            Height = 644,
            Content = apps,
            Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Put(grid, viewport, 40, 92);
        return grid;
    }
}
