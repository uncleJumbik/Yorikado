using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Yorikado;

partial class Shell
{
    bool MotionEnabled => !visual && animations && SystemParameters.ClientAreaAnimation
        && WindowState != WindowState.Minimized;

    static DoubleAnimation Ease(double from, double to, int ms) => new(from, to, TimeSpan.FromMilliseconds(ms))
    {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        FillBehavior = FillBehavior.Stop
    };

    // Commit the resting value before replacing the running clock. Reversals start
    // at the currently displayed position, even on a very short pointer pass.
    void Tween(Animatable target, DependencyProperty property, double from, double to, int ms)
    {
        target.SetValue(property, to);
        target.BeginAnimation(property, MotionEnabled && Math.Abs(from - to) > .00001
            ? Ease(from, to, ms) : null, HandoffBehavior.SnapshotAndReplace);
    }

    void AnimateIn(UIElement item, int ms = 150, double x = 0, double y = 6, double opacity = .28)
    {
        if (!MotionEnabled) return;
        item.BeginAnimation(OpacityProperty, Ease(opacity, 1, ms));
        if (x == 0 && y == 0) return;
        var offset = new TranslateTransform();
        item.RenderTransform = offset;
        if (x != 0) Tween(offset, TranslateTransform.XProperty, x, 0, ms);
        if (y != 0) Tween(offset, TranslateTransform.YProperty, y, 0, ms);
    }

    void EnterPage(FrameworkElement body, Page previous, bool back)
    {
        if (previous == page || !MotionEnabled) return;
        if (previous is >= Page.Home and <= Page.Bar && page is >= Page.Home and <= Page.Bar)
            AnimateIn(body, 185, page > previous ? 12 : -12, 0);
        else
            AnimateIn(body, 180, 0, back ? -7 : 7);
    }

    void DismissToast()
    {
        toastTimer.Stop();
        if (notices.Children.Count == 0) return;
        if (!MotionEnabled) { notices.Children.Clear(); return; }
        var toast = notices.Children[0];
        var fade = Ease(1, 0, 130);
        fade.Completed += (_, _) => notices.Children.Remove(toast);
        toast.BeginAnimation(OpacityProperty, fade);
    }

    // Only the two artwork layers overlap. All previous commands leave the
    // keyboard and hit-test trees synchronously, including on rapid navigation.
    void ChangeArtwork(Grid host, Grid next)
    {
        if (!MotionEnabled || host.Children.Count == 0)
        {
            host.Children.Clear();
            host.Children.Add(next);
            return;
        }

        if (host.Children.Count > 1)
        {
            // A second click can arrive before the first blend finishes. Keep
            // the more visible print as an opaque base, never a partial frame.
            var incoming = host.Children[1];
            int discard = incoming.Opacity < .5 ? 1 : 0;
            incoming.BeginAnimation(OpacityProperty, null);
            host.Children.RemoveAt(discard);
        }
        var previous = host.Children[0];
        host.Children.Add(next);
        var blend = Ease(0, 1, 210);
        blend.Completed += (_, _) =>
        {
            next.BeginAnimation(OpacityProperty, null);
            host.Children.Remove(previous);
        };
        next.BeginAnimation(OpacityProperty, blend);
    }

    void WirePoster(Button button, Border cover, FrameworkElement? hitArea = null)
    {
        // Keep the frame, caption and hit target still. Only the image inside
        // the rounded crop changes size. The library's play button shares its tile.
        button.Template = (ControlTemplate)FindResource("PosterButton");
        var area = hitArea ?? button;
        var zoom = new ScaleTransform(1, 1, .5, .5);
        var image = (ImageBrush)cover.Background;
        image.RelativeTransform = zoom;
        var edge = Box(double.NaN, double.NaN, Clear, 8, "#B3FFFFFF");
        edge.IsHitTestVisible = false;
        edge.Opacity = 0;
        cover.Child = edge;
        bool pointer = false, keyboard = false, hot = false;

        void Update()
        {
            bool next = pointer || keyboard;
            if (hot == next) return;
            hot = next;
            double scale = hot && MotionEnabled ? 1.038 : 1;
            int ms = hot ? 175 : 145;
            Tween(zoom, ScaleTransform.ScaleXProperty, zoom.ScaleX, scale, ms);
            Tween(zoom, ScaleTransform.ScaleYProperty, zoom.ScaleY, scale, ms);
            double from = edge.Opacity;
            edge.Opacity = hot ? 1 : 0;
            edge.BeginAnimation(OpacityProperty, MotionEnabled ? Ease(from, hot ? 1 : 0, 115) : null);
        }

        area.MouseEnter += (_, _) => { pointer = true; Update(); };
        area.MouseLeave += (_, _) => { pointer = false; Update(); };
        button.GotKeyboardFocus += (_, _) =>
        {
            keyboard = InputManager.Current.MostRecentInputDevice is KeyboardDevice;
            Update();
        };
        button.LostKeyboardFocus += (_, _) => { keyboard = false; Update(); };
    }

    void AccentFavorite(FrameworkElement icon)
    {
        if (!MotionEnabled) return;
        icon.RenderTransformOrigin = new Point(.5, .5);
        var size = new ScaleTransform();
        icon.RenderTransform = size;
        Tween(size, ScaleTransform.ScaleXProperty, .80, 1, 135);
        Tween(size, ScaleTransform.ScaleYProperty, .80, 1, 135);
    }
}
