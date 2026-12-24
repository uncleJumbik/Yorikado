using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Yorikado;

internal record Game(string Id, string Name, string Category, string Logo, string Aliases, int Hours);
internal record Visit(int Day, string Pc, int Minutes);
internal record Catalog(Game[] Games, string[] Apps, int Level, int Xp, int NextLevel, Visit[] Visits)
{
    internal static readonly string Assets = Path.Combine(AppContext.BaseDirectory, "Assets");

    public static Catalog Load(string? overrides)
    {
        var path = overrides == null ? null : Path.Combine(overrides, "catalog.json");
        if (path == null || !File.Exists(path)) path = Path.Combine(Assets, "catalog.json");
        var data = JsonSerializer.Deserialize<Catalog>(File.ReadAllText(path), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException(path);
        if (data.Games is not { Length: > 0 } || data.Apps == null || data.Apps.Any(string.IsNullOrWhiteSpace)
            || data.Visits == null || data.Visits.Any(v => v == null || v.Pc == null)
            || data.Games.Any(g => g == null || !Regex.IsMatch(g.Id ?? "", "^[a-z0-9_-]+$")
                || string.IsNullOrWhiteSpace(g.Name) || string.IsNullOrWhiteSpace(g.Logo)
                || g.Aliases == null || g.Category == null)
            || data.Games.Select(g => g.Id).Distinct().Count() != data.Games.Length)
            throw new InvalidDataException("Game IDs must be unique, lower-case slugs.");
        return data;
    }
}

internal interface ILauncher
{
    bool TryLaunch(string id);
}

internal sealed class SimulatedLauncher : ILauncher
{
    public int Attempts { get; private set; }
    public bool TryLaunch(string id) { Attempts++; return false; }
}

// Optional mapping is separate from the public catalog. Never forward a search string or arguments.
internal sealed class LocalLauncher : ILauncher
{
    private readonly Dictionary<string, string> allowed;

    public LocalLauncher(string overrides)
    {
        var file = Path.Combine(overrides, "launchers.json");
        allowed = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? [] : [];
    }

    public bool TryLaunch(string id)
    {
        if (!allowed.TryGetValue(id, out string? path)) return false;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Path.IsPathRooted(path)
            || path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':'
            || !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new FileNotFoundException();
        return Start(path);
    }

    // Only the two local allowlist lookups pass paths here. Never use the shell or accept arguments.
    internal static bool Start(string path)
    {
        using var process = Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(path)!
        });
        return process != null;
    }
}

internal enum Page { Login, Home, Library, Apps, Bar, Profile, Settings }

internal sealed class LibraryViewModel
{
    public string Category = "all";
    public string Search = "";
    public string Selected = "kirisame";
    public int Sort;
    public double Offset;

    public Game[] Filter(Catalog catalog, Yorikado.Core.ClubSession session)
    {
        string q = Search.Trim();
        var games = catalog.Games.Where(g => (Category == "all" || Category == g.Category
                || Category == "favorites" && session.Favorites.Contains(g.Id))
            && (g.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || g.Aliases.Split('|').Any(alias => alias.Contains(q, StringComparison.OrdinalIgnoreCase))));
        var history = session.History.ToList();
        return Sort switch
        {
            1 => games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            2 => games.OrderBy(g => history.IndexOf(g.Id) is var i && i >= 0 ? i : int.MaxValue).ToArray(),
            _ => games.ToArray()
        };
    }
}
