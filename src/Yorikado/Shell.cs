using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Yorikado.Core;

namespace Yorikado;

partial class Shell : Window
{
    readonly ClubSession session;
    readonly Catalog catalog;
    readonly ILauncher launcher;
    readonly bool visual;
    readonly string? overrides;
    readonly Grid stage = new() { Width = 1672, Height = 941, ClipToBounds = true };
    readonly Grid pageSurface = new();
    readonly Grid modalLayer = new();
    readonly Grid notices = new() { IsHitTestVisible = false };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };
    readonly Stack<Page> history = [];
    Page page = Page.Login;
    TextBlock? clockText, dialogBody;
    Action? modalClosed;
    IInputElement? origin;
    int volume = 75, beforeMute = 75;
    bool animations = true;
    double extraY, extraX;
    bool HasModal => modalLayer.Children.Count != 0;

    internal Shell(ClientMode mode, string lang, StationOptions? options = null, bool quick = false)
    {
        visual = mode == ClientMode.VisualTest;
        SetLocale(lang);
        session = new(visual, accounts: new LocalAccounts(T("station.guest")));
        if (mode == ClientMode.Station)
        {
            station = new StationGuestClient(options ?? throw new ArgumentNullException(nameof(options)));
            loginMode = LoginMode.Code;
        }
        // Station guests use bundled cards and a separate per-station list. Demo never reads overrides.
        overrides = mode == ClientMode.Local ? Path.Combine(AppContext.BaseDirectory, "overrides") : null;
        bool invalidSettings = false;
        try { catalog = Catalog.Load(overrides); }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            catalog = Catalog.Load(null);
            invalidSettings = true;
        }
        if (station != null)
        {
            var ids = catalog.Games.Select(g => g.Id).Concat(catalog.Apps.Select(name => name.ToLowerInvariant()));
            stationLaunchers = new StationLaunchList(Path.Combine(AppContext.BaseDirectory, "overrides"), station.StationId, ids);
        }
        try
        {
            launcher = overrides != null && !invalidSettings ? new LocalLauncher(overrides) : new SimulatedLauncher();
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            launcher = new SimulatedLauncher();
            invalidSettings = true;
        }
        if (invalidSettings) Loaded += (_, _) => Toast(T("invalidOverrides"));
        Title = station == null ? "Yorikado" : $"Yorikado — Station {station.StationId}";
        FontFamily = Manrope;
        Background = B(Base);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        stage.Children.Add(pageSurface);
        stage.Children.Add(modalLayer);
        stage.Children.Add(notices);
        var root = new Grid { Background = B(Base) };
        root.Children.Add(new Viewbox { Child = stage });
        Content = root;
        TextOptions.SetTextFormattingMode(root, TextFormattingMode.Ideal);
        root.SizeChanged += (_, e) =>
        {
            var size = e.NewSize;
            double scale = Math.Min(size.Width / 1672, size.Height / 941);
            if (scale <= 0) return;
            extraX = Math.Max(0, size.Width / scale - 1672);
            extraY = Math.Max(0, size.Height / scale - 941);
            stage.Width = 1672 + extraX;
            stage.Height = 941 + extraY;
            Refresh();
        };
        timer.Tick += (_, _) => Tick();
        toastTimer.Tick += (_, _) => DismissToast();
        Loaded += (_, _) => { if (!visual) timer.Start(); if (station != null) TickStation(); };
        Closed += (_, _) => { timer.Stop(); toastTimer.Stop(); CloseStation(); };
        PreviewKeyDown += OnShellKey;
        MouseLeftButtonDown += (_, e) => { if (e.GetPosition(this).Y < 65 && WindowState == WindowState.Normal && !HasModal) DragMove(); };
        if (quick && mode == ClientMode.Demo && session.LoginCode("070707"))
        {
            RestoreSettings();
            page = Page.Home;
        }
        Refresh();
    }

    public void Preview(int id)
    {
        if (id <= 1) return;
        if (id == 9 || id == 10) { OpenLoginMode(id == 9 ? LoginMode.Code : LoginMode.Register); return; }
        session.LoginCode("070707");
        RestoreSettings();
        if (id == 5) { session.ChangeQuantity("cola", 1); session.ChangeQuantity("burger", 1); }
        if (id == 11) featured = "breach";
        if (id is >= 14 and <= 17) settingsTab = id switch { 14 => 2, 15 => 1, 16 => 3, _ => 4 };
        page = id switch
        {
            3 or 12 => Page.Library,
            4 or 13 => Page.Profile,
            5 => Page.Bar,
            6 or (>= 14 and <= 17) => Page.Settings,
            8 => Page.Apps,
            _ => Page.Home
        };
        Refresh();
        if (id == 7) ShowExtension();
        if (id == 12) SortGames();
        if (id == 13) EditCover();
    }

    void Tick()
    {
        if (station != null) { TickStation(); return; }
        if (session.Expired) { Logout(); return; }
        if (clockText != null) clockText.Text = session.SignedIn ? TimeText(session.Seconds) : DateTime.Now.ToString("HH:mm");
        TickSettings();
        if (HasModal) TickExtension();
    }

    void EnterClub()
    {
        ResetLogin();
        RestoreSettings();
        page = Page.Home;
        Refresh(Page.Login);
    }

    void Logout()
    {
        CloseModal();
        ResetSettings();
        ResetCommerce();
        ResetLogin();
        session.Logout();
        history.Clear();
        notices.Children.Clear();
        library = new();
        previewOrigin = null;
        featured = "kirisame";
        lastLaunch = null;
        var previous = page;
        page = Page.Login;
        Refresh(previous);
    }

    void Go(Page target, bool back = false, bool search = false)
    {
        if (!session.SignedIn) return;
        if (station != null && (!station.IsFresh || station.RemainingSeconds <= 0 ||
            target is not (Page.Home or Page.Library or Page.Apps))) return;
        void Navigate()
        {
            if (page != target)
            {
                var previous = page;
                if (!back) history.Push(previous);
                page = target;
                Refresh(previous, back);
            }
            if (back && history.Count != 0) history.Pop();
            if (search) FocusLater(searchField);
            else if (back && target == Page.Library) FocusLater(selectedGameButton);
        }
        if (page != Page.Settings || target == page || CanLeaveSettings(Navigate)) Navigate();
    }

    void OnShellKey(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat && e.Key is Key.Enter or Key.F11 or Key.Escape)
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F11)
        {
            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
                Width = Math.Min(1366, SystemParameters.WorkArea.Width * .92);
                Height = Width * 941 / 1672;
                Left = (SystemParameters.WorkArea.Width - Width) / 2;
                Top = (SystemParameters.WorkArea.Height - Height) / 2;
            }
            else WindowState = WindowState.Maximized;
            e.Handled = true;
        }
        else if (station is { IsFresh: false }) return;
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (HasModal) { if (!CancelSettingsPrompt()) CloseModal(); }
            else if (page == Page.Home && previewOrigin != null) ClearPreview();
            else if (page == Page.Login && loginMode == LoginMode.Register) OpenLoginMode(LoginMode.Phone);
            else if (page != Page.Login && (page != Page.Home || history.Count > 0))
                Go(history.TryPeek(out var last) ? last : Page.Home, true);
        }
        else if (!HasModal && session.SignedIn && e.Key == Key.F && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            Go(Page.Library, search: true);
            e.Handled = true;
        }
    }

    void Refresh() => Refresh(null);
    void Refresh(Page? previous, bool back = false)
    {
        pageSurface.Children.Clear();
        if (station != null) ResetStationControls();
        switchFeature = null;
        searchField = null; selectedGameButton = null; clockText = null;
        double x = extraX / 2, y = extraY / 2;
        if (page == Page.Login)
        {
            // Keep the entire form visible while the print takes the surplus width.
            double split = 688 + extraX * .40;
            var print = Layer(new ImageBrush(Art("login", stage.Width - split, stage.Height).Source)
            {
                Stretch = Stretch.UniformToFill,
                AlignmentY = AlignmentY.Center
            });
            print.Margin = new Thickness(split, 0, 0, 0);
            RenderOptions.SetBitmapScalingMode(print, BitmapScalingMode.HighQuality);
            pageSurface.Children.Add(print);
            bool switchingMode = focusLoginField;
            var form = LoginView();
            Put(pageSurface, form, (split - 688) / 2, y);
            if (switchingMode) AnimateIn(form, 125, y: 0, opacity: .58);
            else if (previous != null) AnimateIn(form, 180);
            LoginChrome(split);
            if (station != null) PaintStation();
            return;
        }
        var body = page switch
        {
            Page.Library => LibraryView(),
            Page.Apps => AppsView(),
            Page.Profile => ProfileView(),
            Page.Bar => BarView(),
            Page.Settings => SettingsView(),
            _ => HomeView()
        };
        body.Width = 1672;
        if (page == Page.Home) y = 0;
        body.Height = 763 + (page == Page.Home ? extraY : 0);
        Put(pageSurface, Box(stage.Width, 1, Line, 0, Clear), 0, 83);
        Put(pageSurface, Header(), x, 0);
        Put(pageSurface, body, x, 94 + y);
        Put(pageSurface, Dock(), 0, 857 + extraY);
        if (station != null) PaintStation();
        if (previous is Page from) EnterPage(body, from, back);
    }

    void Modal(FrameworkElement content)
    {
        if (HasModal) CloseModal();
        origin = Keyboard.FocusedElement;
        pageSurface.IsHitTestVisible = false;
        KeyboardNavigation.SetTabNavigation(pageSurface, KeyboardNavigationMode.None);
        KeyboardNavigation.SetTabNavigation(content, KeyboardNavigationMode.Cycle);
        pageSurface.Effect = new BlurEffect { Radius = 3 };
        var scrim = B("#AD08090A").Clone();
        modalLayer.Background = scrim;
        if (MotionEnabled) Tween(scrim, Brush.OpacityProperty, .25, 1, 150);
        modalLayer.Children.Add(content);
        AnimateIn(content);
        if (!visual) Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (content.IsVisible && !content.IsKeyboardFocusWithin)
                content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        });
    }

    void CloseModal()
    {
        if (!HasModal) return;
        modalLayer.Children.Clear();
        modalLayer.Background = null;
        pageSurface.Effect = null;
        pageSurface.IsHitTestVisible = true;
        KeyboardNavigation.SetTabNavigation(pageSurface, KeyboardNavigationMode.Continue);
        dialogBody = null;
        var callback = modalClosed; modalClosed = null;
        callback?.Invoke();
        if (origin is FrameworkElement saved && saved.IsVisible) saved.Focus();
        origin = null;
    }

    void Dialog(string title, string body, params (string label, Action click)[] choices)
    {
        var card = Box(720, 312, Panel, 14, "#404248");
        var inner = new Grid();
        card.Child = inner;
        Put(inner, Txt(title, 30, true), 35, 30);
        Put(inner, Btn(Icon("close", 26), () => { if (!CancelSettingsPrompt()) CloseModal(); }, 48, 48, tip: T("close"), bg: Clear), 646, 21);
        dialogBody = Txt(body, 20, false, Muted);
        dialogBody.TextWrapping = TextWrapping.Wrap;
        dialogBody.Width = 646;
        Put(inner, dialogBody, 35, 102);
        double width = (650 - (choices.Length - 1) * 14.0) / choices.Length;
        for (int i = 0; i < choices.Length; i++)
        {
            var (label, click) = choices[i];
            Put(inner, Btn(label, () => { CloseModal(); click(); }, width, 54, i == 0, bg: "#292B30"), 34 + i * (width + 14), 216);
        }
        Modal(card);
    }

    void Toast(string message)
    {
        notices.Children.Clear();
        var box = new Border
        {
            Background = B("#FA27292E"),
            Padding = new(24, 14, 24, 14),
            CornerRadius = new(8),
            BorderBrush = B(Line),
            BorderThickness = new(1),
            Child = Txt(message, 19, true),
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new(0, 0, 0, 107)
        };
        notices.Children.Add(box);
        AnimateIn(box, 160, y: 8);
        toastTimer.Stop();
        toastTimer.Start();
    }
}
