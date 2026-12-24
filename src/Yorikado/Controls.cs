using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Yorikado;

partial class Shell
{
    const string White = "#F6F4EF", Muted = "#B1B3BA", Accent = "#FF714D", Panel = "#1A1C20", Line = "#303237",
        Ink = "#101114", Clear = "Transparent", Base = "#101114", Danger = "#FF917F";
    static readonly Dictionary<string, SolidColorBrush> brushes = [];
    static readonly Dictionary<(string, int), WeakReference<BitmapImage>> images = [];
    static readonly FontFamily Manrope = new(new Uri(Catalog.Assets + "/"), "./fonts/#Manrope, Segoe UI");
    Dictionary<string, string> translations = [];
    string locale = "ru";

    void SetLocale(string lang)
    {
        locale = lang;
        translations.Clear();
        foreach (string file in Directory.EnumerateFiles(Catalog.Assets, lang + ".*.json"))
            foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!)
                translations.Add(pair.Key, pair.Value);
    }

    string T(string key) => translations.GetValueOrDefault(key, key);
    static string Money(int kopecks) => $"{kopecks / 100}\u00a0₽";
    static string TimeText(int seconds) => $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}";

    static Brush B(string hex)
    {
        if (brushes.TryGetValue(hex, out var brush)) return brush;
        brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brushes[hex] = brush;
    }

    static LinearGradientBrush Fade(bool horizontal, params (double at, string color)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = horizontal ? new(1, 0) : new(0, 1) };
        foreach (var (offset, color) in stops) brush.GradientStops.Add(new((Color)ColorConverter.ConvertFromString(color), offset));
        brush.Freeze();
        return brush;
    }

    static Border Layer(Brush brush) => new() { Background = brush, IsHitTestVisible = false };
    static Grid GridOf(params UIElement[] children)
    {
        Grid grid = new();
        foreach (var child in children) grid.Children.Add(child);
        return grid;
    }

    // Layout anchors in the reference coordinate system, within reusable grid components.
    static void Put(Panel parent, FrameworkElement child, double x, double y)
    {
        child.HorizontalAlignment = HorizontalAlignment.Left;
        child.VerticalAlignment = VerticalAlignment.Top;
        child.Margin = new Thickness(x, y, 0, 0);
        parent.Children.Add(child);
    }

    static StackPanel Row(double gap, params FrameworkElement[] parts)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var element in parts)
        {
            element.VerticalAlignment = VerticalAlignment.Center;
            if (row.Children.Count > 0) element.Margin = new Thickness(gap, 0, 0, 0);
            row.Children.Add(element);
        }
        return row;
    }

    static TextBlock Txt(string text, double size = 20, bool bold = false, string color = White) => new()
    {
        Text = text,
        Foreground = B(color),
        FontSize = size,
        FontFamily = Manrope,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Medium,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    static Border Box(double w, double h, string bg = Panel, double radius = 10, string stroke = Line) => new()
    {
        Width = w,
        Height = h,
        CornerRadius = new(radius),
        Background = B(bg),
        BorderBrush = B(stroke),
        BorderThickness = new(stroke == Clear ? 0 : 1)
    };

    static Button Btn(object content, Action click, double w, double h, bool primary = false, string tip = "", string bg = Panel, double radius = 8)
    {
        string label = tip.Length > 0 ? tip : content as string ?? (content as TextBlock)?.Text ?? "";
        var button = new Button
        {
            Tag = new CornerRadius(radius),
            Width = w,
            Height = h,
            BorderThickness = new(0),
            Background = B(primary ? Accent : bg),
            Foreground = B(primary ? Ink : White),
            Content = content is string s ? Txt(s, 20, true, primary ? Ink : White) : content
        };
        AutomationProperties.SetName(button, label);
        if (tip.Length > 0) button.ToolTip = tip;
        button.Click += (_, _) => click();
        return button;
    }

    static Button Outline(Button button, string stroke = Line, double width = 1)
    {
        button.BorderBrush = B(stroke);
        button.BorderThickness = new(width);
        return button;
    }

    string? CustomArt(string key)
    {
        if (overrides == null) return null;
        string path = Path.Combine(overrides, "art", key + ".png");
        return File.Exists(path) ? path : null;
    }

    Image Art(string key, double w, double h)
    {
        string path = CustomArt(key) ?? Path.Combine(Catalog.Assets, "art", key + ".png");
        var picture = new Image { Width = w, Height = h, Stretch = Stretch.UniformToFill, ClipToBounds = true, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        int decode = w <= 120 ? 220 : 0;
        var cacheKey = (path, decode);
        if (images.TryGetValue(cacheKey, out var cached) && cached.TryGetTarget(out var source))
            picture.Source = source;
        else
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                if (decode > 0) image.DecodePixelWidth = decode;
                image.UriSource = new Uri(path);
                image.EndInit();
                image.Freeze();
                picture.Source = image;
                images[cacheKey] = new(image);
            }
            catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
            {
                if (key != "clouds") picture.Source = Art("clouds", w, h).Source;
            }
        }
        return picture;
    }

    static void Round(FrameworkElement item, double w, double h, double radius)
        => item.Clip = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius);

    static void FocusLater(FrameworkElement? item)
    {
        if (item != null) item.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (item.IsVisible && item.IsEnabled) item.Focus();
        });
    }

    TextBox Input(string value, int length = 40) => new()
    {
        Text = value,
        MaxLength = length,
        Foreground = B(White),
        CaretBrush = B(Accent),
        SelectionBrush = B(Accent),
        Background = Brushes.Transparent,
        BorderThickness = new(0),
        FontSize = 20,
        FontFamily = Manrope,
        VerticalContentAlignment = VerticalAlignment.Center,
        Padding = new(4),
        FocusVisualStyle = null
    };
}
