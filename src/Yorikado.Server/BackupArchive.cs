using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yorikado.Server;

// The only portable files are the configured visit histories, their rate and shift boundaries.
// Access credentials and station profiles are deliberately not part of this format.
internal static class BackupArchive
{
    internal const string Seven = "station-07.json";
    internal static string StationFile(string id) => $"station-{id}.json";
    internal sealed record Image(int Version, string[] Ids, Dictionary<string, byte[]> Files);
    internal const string Tariff = "tariff.json", Shifts = "shifts.json";
    private const string Index = "manifest.json";
    private const int MaxBytes = 64 * 1024 * 1024, MaxManifest = 16 * 1024;
    private sealed record Item(string Name, long Length, string Sha256);
    private sealed record Manifest(int FormatVersion, bool Paired, bool HasTariff, bool HasShifts, Item[] Files,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? StationIds = null);
    private static readonly JsonSerializerOptions DataJson = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true
    };
    private static readonly JsonSerializerOptions IndexJson = new(DataJson) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static string[] Names(string[] ids, bool tariff, bool shifts)
    {
        var names = ids.Select(StationFile).ToList();
        if (tariff) names.Add(Tariff);
        if (shifts) names.Add(Shifts);
        return names.ToArray();
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static byte[] Read(Stream stream, long length, int limit)
    {
        if (length <= 0 || length > limit) throw new InvalidDataException("Invalid backup size.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Invalid entry length.");
        return bytes;
    }

    internal static void Write(Stream output, string source, string[] ids)
    {
        bool tariff = OfflineBackup.HasFile(source, Tariff);
        bool shifts = OfflineBackup.HasFile(source, Shifts);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        int remaining = MaxBytes;
        var items = new List<Item>();
        foreach (string name in Names(ids, tariff, shifts))
        {
            if (!OfflineBackup.HasFile(source, name)) throw new InvalidDataException();
            using var input = File.OpenRead(Path.Combine(source, name));
            byte[] data = Read(input, input.Length, remaining);
            remaining -= data.Length;
            items.Add(new Item(name, data.Length, Digest(data)));
            using var entry = zip.CreateEntry(name).Open();
            entry.Write(data);
        }
        using var manifest = zip.CreateEntry(Index).Open();
        bool legacy = StationRoster.Legacy(ids);
        JsonSerializer.Serialize(manifest, new Manifest(legacy ? 1 : 2, ids.Length > 1, tariff, shifts,
            items.ToArray(), legacy ? null : ids), IndexJson);
    }

    // Only open fixed names. No ZIP-controlled path is ever passed to the filesystem.
    internal static Image Verify(Stream input)
    {
        if (input.Length > MaxBytes + 1024 * 1024) throw new InvalidDataException();
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count < 2 || zip.Entries.Count > StationRoster.Maximum + 3) throw new InvalidDataException();
        var index = zip.GetEntry(Index) ?? throw new InvalidDataException();
        Manifest manifest;
        using (var stream = index.Open())
            manifest = JsonSerializer.Deserialize<Manifest>(Read(stream, index.Length, MaxManifest), IndexJson)
                ?? throw new InvalidDataException();
        if (manifest.Files == null) throw new InvalidDataException();
        string[] ids = manifest switch
        {
            { FormatVersion: 1, StationIds: null } => manifest.Paired ? StationRoster.DefaultPair : ["07"],
            { FormatVersion: 2, Paired: true, StationIds: not null } => StationRoster.FromData(manifest.StationIds),
            _ => throw new InvalidDataException("Unknown roster format.")
        };
        if (manifest.FormatVersion == 2 && StationRoster.Legacy(ids)) throw new InvalidDataException();
        var names = Names(ids, manifest.HasTariff, manifest.HasShifts);
        if (zip.Entries.Count != names.Length + 1 || manifest.Files.Length != names.Length)
            throw new InvalidDataException();

        int remaining = MaxBytes;
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            var item = Array.Find(manifest.Files, x => x?.Name == name);
            var entry = zip.GetEntry(name);
            if (item == null || entry == null || entry.FullName != name || entry.Length != item.Length)
                throw new InvalidDataException();
            using var stream = entry.Open();
            byte[] data = Read(stream, entry.Length, remaining);
            remaining -= data.Length;
            if (item.Sha256 != Digest(data)) throw new InvalidDataException();
            files.Add(name, data);
        }

        // Reuse the server's schema, receipt and shift boundary checks without touching live data.
        long revision = manifest.HasTariff ? TariffBook.CheckBackup(files[Tariff], DataJson) : 1;
        var histories = ids.ToDictionary(id => id,
            id => StationStore.CheckBackup(files[StationFile(id)], id, revision, DataJson));
        if (manifest.HasShifts) ShiftBook.CheckBackup(files[Shifts], histories, DataJson);
        return new Image(manifest.FormatVersion, ids, files);
    }
}
