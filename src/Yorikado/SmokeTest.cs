using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;

namespace Yorikado;

partial class Shell
{
    // Run the same WPF controls and routed events off-screen. No external launcher is invoked.
    internal void SmokeTest()
    {
        static void Expect(bool ok, string step)
        {
            if (!ok) throw new InvalidOperationException(step);
        }

        static IEnumerable<DependencyObject> Descendants(DependencyObject node)
        {
            yield return node;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                foreach (var child in Descendants(VisualTreeHelper.GetChild(node, i))) yield return child;
        }
        var root = (FrameworkElement)Content;
        IEnumerable<T> Find<T>() where T : DependencyObject
        {
            root.Measure(new Size(1672, 941));
            root.Arrange(new Rect(0, 0, 1672, 941));
            root.UpdateLayout();
            return Descendants(HasModal ? modalLayer : pageSurface).OfType<T>();
        }
        Button ButtonNamed(string name) => Find<Button>().FirstOrDefault(b =>
            AutomationProperties.GetName(b) == name || AutomationProperties.GetAutomationId(b) == name)
            ?? throw new InvalidOperationException("Missing action: " + name);
        void Click(string name)
        {
            var b = ButtonNamed(name);
            Expect(b.IsEnabled, name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        void CheckPoster(Button card, bool libraryCard = false)
        {
            var area = libraryCard ? (FrameworkElement)card.Parent : card;
            var image = Descendants(card).OfType<Border>().Select(b => b.Background).OfType<ImageBrush>().Single();
            var zoom = (ScaleTransform)image.RelativeTransform;
            double RestingZoom() => (double)zoom.GetAnimationBaseValue(ScaleTransform.ScaleXProperty);
            void Pointer(RoutedEvent action) =>
                area.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = action });

            var size = area.RenderSize;
            for (int i = 0; i < 3; i++)
            {
                Pointer(Mouse.MouseEnterEvent);
                Expect(MotionEnabled ? RestingZoom() is > 1 and < 1.05 : RestingZoom() == 1, "hover zoom target");
                Pointer(Mouse.MouseLeaveEvent);
                Expect(RestingZoom() == 1 && area.RenderSize == size, "hover reversal and fixed hit target");
            }
        }

        Click("login.secondary");
        Expect(loginMode == LoginMode.Register, "registration link");
        Click("login.secondary");
        Click("login.eye");
        Expect(revealedPassword?.Visibility == Visibility.Visible, "password visibility");
        Click("login.eye");
        Click("login.codeTab");
        var code = Find<TextBox>().First(t => AutomationProperties.GetAutomationId(t) == "login.code");
        code.Text = "123456";
        Click("login.submit");
        Expect(page == Page.Login && !session.SignedIn, "reject incorrect code");
        Click("login.demo");
        Expect(code.Text == "070707", "demo code fill");
        Click("login.submit");
        Expect(page == Page.Home && session.SignedIn, "enter");
        Expect(session.Name == T("station.guest"), "neutral guest name");
        var recent = ButtonNamed("recent.breach");
        CheckPoster(recent);
        Click("recent.ember");
        Click("recent.sprout");
        Click("Breach 07");
        Expect(ReferenceEquals(recent, ButtonNamed("recent.breach")), "preview reuses recent cards");
        Expect(Find<Button>().Count(b => AutomationProperties.GetName(b) == T("play")) == 1, "one live play action");
        Expect(Featured.Id == "breach", "recent preview");
        Click(T("returnPoster"));
        Expect(Featured.Id == "kirisame", "return to poster");
        Click("Breach 07");
        Click(T("play"));
        Click(T("play"));
        Expect(launcher is SimulatedLauncher { Attempts: 1 } && session.Recent[0] == "breach", "single dispatch");
        Expect(notices.Children.OfType<Border>().Single().Child is TextBlock gameToast &&
            gameToast.Text == T("demoLaunch") + "Breach 07", "simulated game notice");
        Expect(Art("absent-test-art", 80, 80).Source != null, "missing picture fallback");
        Click(T("addFav"));
        Click(T("games"));
        var firstCard = ButtonNamed("game.breach");
        CheckPoster(firstCard, true);
        Click(T("games"));
        Expect(ReferenceEquals(firstCard, ButtonNamed("game.breach")), "repeat navigation preserves controls");
        Click(T("favorites"));
        searchField!.Text = "КС2";
        Expect(library.Filter(catalog, session).Length == 1, "alias and favorite");
        searchField.Text = "no such game";
        Click(T("reset"));
        Expect(library.Filter(catalog, session).Length >= 12, "reset");
        Click(T("adventure"));
        Expect(library.Filter(catalog, session).All(x => x.Category == "adventure"), "adventure filter");
        Click(T("all"));
        Click(T("sort"));
        Click(T("sorts").Split('|')[1]);
        Expect(!HasModal && library.Sort == 1, "sorting popover");
        var ember = ButtonNamed("game.ember");
        Click(T("removeFav") + " · Breach 07");
        Expect(!session.Favorites.Contains("breach"), "remove from card");
        Click(T("addFav") + " · Breach 07");
        Click("game.ember");
        Expect(ReferenceEquals(ember, selectedGameButton), "selection and favorites preserve hovered tile");
        Expect(ButtonNamed(T("play") + " · Emberfall").Visibility == Visibility.Visible, "active play button");
        Click(T("play") + " · Emberfall");
        Expect(session.Recent[0] == "ember", "library launch button");
        Click(T("volume"));
        var slider = Find<Slider>().Single();
        Expect(Find<System.Windows.Controls.Primitives.Thumb>().Any(t => t.ActualWidth > 0), "slider thumb");
        slider.Value = 60;
        Expect(volume == 60, "volume slider");
        int initialVolume = volume;
        Click(T("mute"));
        Expect(volume == 0, "mute from dock");
        Click(T("mute"));
        Expect(volume == initialVolume, "restore volume");
        CloseModal();
        Click(session.Name);
        Click(T("rename"));
        Find<TextBox>().First().Text = "Akira";
        Click(T("save"));
        Expect(session.Name == "Akira", "name");
        Click(T("cover")); Click(T("cancel"));
        Click(T("bar"));
        string add = CText("plus") + " · ";
        Click(add + CText("cola")); Click(add + CText("burger"));
        Expect(session.Total == 37000, "cart total");
        Click(add + CText("cola"));
        Expect(session.Total == 49000, "quantity");
        Click(CText("minus") + " · " + CText("cola"));
        Click(CText("buy")); Click(CText("confirm"));
        Expect(session.Balance == 48000 && session.Cart.Count == 0, "checkout");
        Click(T("extend")); Click(CText("close"));
        Expect(page == Page.Bar && session.Balance == 48000, "cancel extension");
        Click(T("extend"));
        Click(CText("extend", Money(18000)));
        Expect(session.Balance == 30000 && page == Page.Bar, "extension");
        Click(T("extend")); Click(CText("180") + " · " + Money(45000));
        Expect(!ButtonNamed(CText("extend", Money(45000))).IsEnabled, "overdraft");
        CloseModal();
        Click(T("settings"));
        Expect(page == Page.Settings, "settings");
        draftPc = draftPc with { Resolution = 1 };
        ApplyPc();
        Expect(HasModal && CancelSettingsPrompt() && savedPc.Resolution == 0, "revert display");
        draftPc = draftPc with { Resolution = 1 };
        ApplyPc();
        Click(T("close"));
        Expect(!HasModal && videoPreviewStart == null && savedPc.Resolution == 0, "dismiss display preview");
        draftPc = draftPc with { Resolution = 2 };
        ApplyPc();
        videoPreviewStart -= 16 * System.Diagnostics.Stopwatch.Frequency;
        TickSettings();
        Expect(!HasModal && draftPc.Resolution == 0, "timeout rollback");
        draftPc = draftPc with { Resolution = 1 };
        ApplyPc();
        Click(T("s.keep"));
        Expect(savedPc.Resolution == 1, "keep display");
        draftPc = draftPc with { Motion = false };
        ApplyPc();
        Click(T("games"));
        Expect(!MotionEnabled && navUnderline?.Offset.HasAnimatedProperties == false, "disable motion");
        CheckPoster(ButtonNamed("game.breach"), true);
        Click(T("apps"));
        Click("Discord");
        Expect(notices.Children.OfType<Border>().Single().Child is TextBlock appToast &&
            appToast.Text == T("demoLaunch") + "Discord", "simulated app notice");
        Click(T("help")); Click(T("confirmCall"));
        Expect(session.Requests.Count == 1, "support");
        Click(T("exit")); Click(T("exit"));
        Expect(!session.SignedIn && page == Page.Login && loginCode.Length == 0, "logout");
        Close();
    }
}
