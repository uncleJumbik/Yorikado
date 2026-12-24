using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;

namespace Yorikado.Server;

// Client profiles may be moved out of the server folder after setup.
// Only their password hashes in stations.json are needed by the running server.
internal sealed class StationAccounts
{
    private static readonly PasswordHasher<string> Hasher = new();
    private const string Config = "stations.json";
    public required int Schema { get; init; }
    public required Dictionary<string, string> Stations { get; init; }

    private static readonly JsonSerializerOptions ConfigJson = new(JsonSerializerOptions.Web)
        { AllowDuplicateProperties = false };

    public static StationAccounts? Load(string directory)
    {
        string config = Path.Combine(directory, Config);
        // Never derive the roster from files. An orphaned station must not silently disappear from backups.
        var states = Directory.EnumerateFiles(directory, "station-*.json")
            .Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(config))
        {
            // Never reopen the anonymous legacy route after incomplete enrollment.
            if (states.Any(name => name != "station-07.json") ||
                Directory.Exists(Path.Combine(directory, "profiles")) ||
                File.Exists(config + ".tmp") || Directory.Exists(config))
                throw new InvalidDataException("Incomplete station configuration.");
            return null;
        }
        var result = JsonSerializer.Deserialize<StationAccounts>(File.ReadAllBytes(config), ConfigJson);
        if (result?.Stations == null) throw new InvalidDataException();
        var ids = StationRoster.FromData(result.Stations.Keys);
        if (result.Schema != (StationRoster.Legacy(ids) ? 1 : 2) ||
            !states.SetEquals(ids.Select(id => $"station-{id}.json")))
            throw new InvalidDataException("Unknown or incomplete station configuration.");
        foreach (string id in ids)
        {
            if (!result.Stations.TryGetValue(id, out string? hash) || string.IsNullOrEmpty(hash) ||
                Convert.FromBase64String(hash).Length < 32 ||
                !File.Exists(Path.Combine(directory, $"station-{id}.json")))
                throw new InvalidDataException("Missing station data.");
        }
        return result;
    }

    internal static void Create(string directory, string[] ids)
    {
        string profiles = Path.Combine(directory, "profiles");
        Directory.CreateDirectory(profiles);
        var config = new StationAccounts { Schema = StationRoster.Legacy(ids) ? 1 : 2, Stations = [] };
        foreach (string id in ids)
        {
            string secret = RandomNumberGenerator.GetHexString(64);
            config.Stations.Add(id, Hasher.HashPassword(id, secret));
            CreateFile(Path.Combine(profiles, $"station-{id}.json"), new { stationId = id, secret });
        }
        string path = Path.Combine(directory, Config);
        CreateFile(path + ".tmp", config);
        File.Move(path + ".tmp", path, overwrite: false);
    }

    private static void CreateFile<T>(string path, T data)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, data, JsonSerializerOptions.Web);
        stream.Flush(true);
    }

    public bool Matches(string id, string? secret) =>
        secret is { Length: 64 } && Stations.TryGetValue(id, out var hash) &&
        Hasher.VerifyHashedPassword(id, hash, secret) != PasswordVerificationResult.Failed;
}
