using System.Text.Json;

namespace Yorikado.Core;

public enum LaunchAvailability { Unavailable, Missing, Ready }

/// <summary>Local, station-specific bindings for the bundled catalog. Never populated by the guest API.</summary>
public sealed class StationLaunchList
{
    private readonly Dictionary<string, string> paths = new(StringComparer.Ordinal);
    private readonly string file;
    private readonly HashSet<string> ids;
    public bool Invalid { get; }

    public StationLaunchList(string directory, string stationId, IEnumerable<string> catalogIds)
    {
        if (!StationOptions.IsValidId(stationId)) throw new ArgumentException("Invalid station ID.");
        ids = new(catalogIds, StringComparer.Ordinal);
        file = Path.Combine(directory, $"station-{stationId}.launchers.json");
        try { paths = Read(); }
        catch (Exception e) when (ConfigurationError(e)) { Invalid = true; }
    }

    private static bool ConfigurationError(Exception error) => error is IOException or UnauthorizedAccessException
        or JsonException or InvalidDataException or ArgumentException or NotSupportedException or InvalidOperationException;

    // Validate the entire list before enabling any entry. An absent list enables nothing.
    private Dictionary<string, string> Read()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!IsLocalFile(file)) return result;
        using var stream = File.OpenRead(file);
        if (stream.Length > 65536) throw new InvalidDataException();
        using var reader = new StreamReader(stream, new System.Text.UTF8Encoding(false, true));
        using var json = JsonDocument.Parse(reader.ReadToEnd());
        if (json.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        foreach (var binding in json.RootElement.EnumerateObject())
        {
            if (!ids.Contains(binding.Name) || binding.Value.ValueKind != JsonValueKind.String ||
                binding.Value.GetString() is not { } target || !ValidExe(target) ||
                !result.TryAdd(binding.Name, target)) throw new InvalidDataException();
        }
        return result;
    }

    // Only canonical Windows drive paths, no URI, UNC, arguments, ADS, environment expansion or traversal.
    private static bool ValidExe(string path)
    {
        if (path.Length < 8 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.Contains('%') || path.Contains('/')) return false;
        foreach (var part in path[3..].Split('\\'))
        {
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') || part.Any(char.IsControl) ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        }
        return Path.GetFileNameWithoutExtension(path).Length > 0;
    }

    // Reject redirects before looking up any children. The operator owns both directories and binaries.
    private static bool IsLocalFile(string path)
    {
        if (!OperatingSystem.IsWindows() || path.Length < 4 || !Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) ||
            new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return false;
        try
        {
            for (int i = 3; i < path.Length; i++)
                if (path[i] == '\\' && File.GetAttributes(path[..i]).HasFlag(FileAttributes.ReparsePoint))
                    return false;
            return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public LaunchAvailability Status(string id)
    {
        if (!paths.TryGetValue(id, out var path)) return LaunchAvailability.Unavailable;
        try { return IsLocalFile(path) ? LaunchAvailability.Ready : LaunchAvailability.Missing; }
        catch (Exception e) when (ConfigurationError(e)) { return LaunchAvailability.Unavailable; }
    }

    // A changed file cannot redirect a pending click. New bindings need a client restart.
    public string? Resolve(string id)
    {
        if (!paths.TryGetValue(id, out var path)) return null;
        try
        {
            if (Read().GetValueOrDefault(id) == path) return IsLocalFile(path) ? path : null;
            paths.Remove(id);
        }
        catch (Exception e) when (ConfigurationError(e)) { paths.Clear(); }
        return null;
    }
}
