using System.Text.Json;

namespace Yorikado.Core;

/// <summary>One immutable station identity for the lifetime of a client.</summary>
public sealed class StationOptions
{
    // The local profile identifies a candidate station. Only the server's roster enables a route.
    public static bool IsValidId(string? id) => id is { Length: 2 } && id != "00" && id.All(char.IsAsciiDigit);

    public string StationId { get; }
    public int Port { get; }
    internal string? Secret { get; }

    internal StationOptions(int port) : this("07", port, null) { }

    private StationOptions(string id, int port, string? secret)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        StationId = id;
        Port = port;
        Secret = secret;
    }

    /// <summary>Success with no station means a normal, demo or visual run.</summary>
    public static bool TryParse(string[] args, out StationOptions? station)
    {
        station = null;
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (args.Any(a => a.Equals("--demo", comparison) || a.Equals("--visual-test", comparison) ||
            a.Equals("--smoke-test", comparison))) return true;

        string? id = null, path = null;
        int? port = null;
        for (int i = 0; i < args.Length; i++)
        {
            var flag = args[i];
            if (flag.Equals("--station", comparison))
            {
                if (id != null || ++i >= args.Length || !IsValidId(args[i])) return false;
                id = args[i];
            }
            else if (flag.Equals("--station-profile", comparison))
            {
                if (path != null || ++i >= args.Length || !Path.IsPathFullyQualified(args[i])) return false;
                path = args[i];
            }
            else if (flag.Equals("--port", comparison))
            {
                if (port != null || ++i >= args.Length || !int.TryParse(args[i], out int number) ||
                    number is < 1 or > 65535) return false;
                port = number;
            }
            else if (flag.StartsWith("--station", comparison) || flag.StartsWith("--port", comparison))
                return false;
        }
        if (id == null) return path == null && port == null;
        if (id != "07" && path == null) return false;

        string? secret = null;
        if (path != null)
        {
            // Validate the entire local profile before creating a window or an HTTP client.
            if (OperatingSystem.IsWindows() && (!char.IsAsciiLetter(path[0]) || path[1] != ':')) return false;
            try
            {
                using var profile = JsonDocument.Parse(File.ReadAllText(path));
                var root = profile.RootElement;
                if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
                    !root.TryGetProperty("stationId", out var stationId) || stationId.ValueKind != JsonValueKind.String ||
                    stationId.GetString() != id || !root.TryGetProperty("secret", out var key) ||
                    key.ValueKind != JsonValueKind.String) return false;

                secret = key.GetString();
                if (secret is not { Length: 64 } || !secret.All(char.IsAsciiHexDigitUpper)) return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or ArgumentException or NotSupportedException or InvalidOperationException or System.Security.SecurityException)
            {
                return false;
            }
        }
        station = new StationOptions(id, port ?? 5077, secret);
        return true;
    }
}
