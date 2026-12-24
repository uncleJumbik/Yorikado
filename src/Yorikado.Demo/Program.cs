using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;

namespace Yorikado.Demo;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 0) return 2;

        // The apphost points at Client\Yorikado.Demo.dll. Never resolve a program
        // against the caller's current directory, the search path or a shell.
        var client = AppContext.BaseDirectory;
        var russian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ||
                      CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "ru";
        var start = new ProcessStartInfo(Path.Combine(client, "Yorikado.exe"))
        {
            WorkingDirectory = client,
            UseShellExecute = false,
            ArgumentList = { "--demo", "--windowed", "--quick-start", "--locale", russian ? "ru-RU" : "en-US" }
        };
        try
        {
            using var process = Process.Start(start);
            if (process is null) return 1;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            var message = russian
                ? @"Не удалось открыть Client\Yorikado.exe. Распакуйте весь ZIP в новую папку и снова запустите Yorikado Demo.exe."
                : @"Could not open Client\Yorikado.exe. Extract the entire ZIP into a new folder and run Yorikado Demo.exe again.";
            MessageBox.Show(message, "Yorikado Demo", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }
}
