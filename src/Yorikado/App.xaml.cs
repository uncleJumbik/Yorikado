using System.Windows;
using System.IO;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Yorikado.Core;

namespace Yorikado;

internal enum ClientMode { Demo, Local, VisualTest, Station }

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string? Option(string name) => Array.FindIndex(e.Args, arg => arg.Equals(name, StringComparison.OrdinalIgnoreCase)) is int i && i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
        bool Has(string flag) => e.Args.Contains(flag, StringComparer.OrdinalIgnoreCase);
        // Quick access is exclusive to the disposable offline demo account.
        bool quick = Has("--quick-start");
        if (quick && (!Has("--demo") || Has("--visual-test") || Has("--smoke-test") ||
            e.Args.Any(a => a.StartsWith("--station", StringComparison.OrdinalIgnoreCase)) || Has("--port")))
        {
            Shutdown(2);
            return;
        }
        bool visual = Has("--visual-test");
        var mode = visual ? ClientMode.VisualTest : Has("--demo") ? ClientMode.Demo : ClientMode.Local;
        bool export = visual && (e.Args.Contains("--all") || Option("--output") != null);
        string locale = Option("--locale")?.StartsWith("en") == true ? "en" : "ru";
        var size = (Option("--size") ?? "1672x941").Split('x');
        if (size.Length != 2 || !int.TryParse(size[0], out int width) || !int.TryParse(size[1], out int height)
            || width is < 640 or > 8192 || height is < 480 or > 4320)
        {
            Shutdown(2);
            return;
        }

        if (Has("--smoke-test"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { new Shell(ClientMode.Demo, locale).SmokeTest(); Shutdown(0); }
            catch (Exception ex) { File.WriteAllText("smoke-error.log", ex.ToString()); Shutdown(1); }
            return;
        }

        string[] names = ["01-login", "02-home", "03-library", "04-profile", "05-bar", "06-settings", "07-extend", "08-apps", "09-code", "10-register",
            "11-feature", "12-sort", "13-cover", "14-sound", "15-mouse", "16-keyboard", "17-interface"];
        int screen = int.TryParse(Option("--screen"), out var n) && n >= 1 && n <= names.Length ? n : 1;
        if (export)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                string path = Path.GetFullPath(Option("--output") ?? "artifacts/screens");
                if (path.Split(Path.DirectorySeparatorChar).Any(part =>
                    part.Equals("references", StringComparison.OrdinalIgnoreCase) ||
                    part.Equals("overrides", StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("Choose a separate output directory.");
                Directory.CreateDirectory(path);
                double dpi = double.TryParse(Option("--dpi"), CultureInfo.InvariantCulture, out double d) ? Math.Clamp(d, 96, 288) : 96;
                foreach (var id in e.Args.Contains("--all") ? Enumerable.Range(1, 7) : [screen])
                {
                    var shell = new Shell(mode, locale);
                    shell.Preview(id);
                    var root = (FrameworkElement)shell.Content;
                    var bounds = new Size(width * 96 / dpi, height * 96 / dpi);
                    root.Measure(bounds);
                    root.Arrange(new Rect(bounds));
                    root.UpdateLayout();
                    Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    root.UpdateLayout();
                    var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.Combine(path, names[id - 1] + ".png"));
                    encoder.Save(file);
                    shell.Close();
                }
                Shutdown(0);
            }
            catch (Exception ex) { File.WriteAllText("visual-error.log", ex.ToString()); Shutdown(1); }
            return;
        }

        // Demo, smoke and visual runs never create an HTTP client, even with mixed flags.
        if (!StationOptions.TryParse(e.Args, out var station))
        {
            Shutdown(2);
            return;
        }
        if (station != null) mode = ClientMode.Station;
        var window = new Shell(mode, locale, station, quick);
        if (visual) window.Preview(screen);
        if (visual || e.Args.Contains("--windowed"))
        {
            window.Width = visual ? width : Math.Min(1366, SystemParameters.WorkArea.Width * .94);
            window.Height = visual ? height : window.Width * 941 / 1672;
            window.WindowState = WindowState.Normal;
        }
        else window.WindowState = WindowState.Maximized;
        window.Show();
    }
}
