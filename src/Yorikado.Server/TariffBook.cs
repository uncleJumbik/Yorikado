using System.Text.Json;
using Yorikado.Core;

namespace Yorikado.Server;

public sealed record Quote(int Minutes, long AmountKopecks);
public sealed record TariffView(string Name, long Revision, int HourlyKopecks, Quote[] Quotes);
public sealed record Calculation(string StationId, string Action, DateTimeOffset AtUtc, int Minutes,
    string TariffName, long TariffRevision, int HourlyKopecks, long AmountKopecks);

internal sealed class TariffBook
{
    private sealed record Rate(long Revision, int HourlyKopecks);

    private const string Name = "Тестовый";
    private const int MaximumRate = 99_999_999;
    private static readonly int[] Durations = [30, 60, 120, 180];
    private readonly string path;
    private Rate current;

    // Both stores hold this lock from price validation through atomic station commit.
    internal object SyncRoot { get; } = new();

    internal TariffBook(string directory)
    {
        path = Path.Combine(directory, "tariff.json");
        current = File.Exists(path)
            ? Decode(File.ReadAllBytes(path))
            : new Rate(1, DemoData.Tariffs.Single(item => item.Minutes == 60).Price);
    }

    internal static long CheckBackup(byte[] data, JsonSerializerOptions options) => Decode(data, options).Revision;

    private static Rate Decode(byte[] data, JsonSerializerOptions? options = null)
    {
        var rate = JsonSerializer.Deserialize<Rate>(data, options) ?? throw new InvalidDataException();
        if (rate.Revision < 1 || rate.HourlyKopecks is < 1 or > MaximumRate)
            throw new InvalidDataException("Invalid test tariff.");
        return rate;
    }

    // Round half a kopeck up. No floating point arithmetic, even for custom durations.
    private long Amount(int minutes) => (current.HourlyKopecks * (long)minutes + 30) / 60;

    public TariffView Read()
    {
        lock (SyncRoot)
            return new TariffView(Name, current.Revision, current.HourlyKopecks,
                [.. Durations.Select(minutes => new Quote(minutes, Amount(minutes)))]);
    }

    public TariffView Update(long expectedRevision, int hourlyKopecks)
    {
        lock (SyncRoot)
        {
            if (hourlyKopecks is < 1 or > MaximumRate) throw new StationException(400, "invalid_rate");
            if (expectedRevision != current.Revision) throw new StationException(409, "stale_tariff");
            if (hourlyKopecks == current.HourlyKopecks) return Read();
            var next = new Rate(checked(current.Revision + 1), hourlyKopecks);
            AtomicJson.Save(path, next);
            current = next;
            return Read();
        }
    }

    internal Calculation Confirm(string stationId, Command command, DateTimeOffset now)
    {
        // Old clients had no tariff version. Only allow that for the original rate.
        if ((command.TariffRevision ?? 1) != current.Revision)
            throw new StationException(409, "stale_tariff");
        int minutes = command.Minutes!.Value;
        return new Calculation(stationId, command.Action, now, minutes,
            Name, current.Revision, current.HourlyKopecks, Amount(minutes));
    }
}

internal static class AtomicJson
{
    internal static void Save<T>(string path, T next)
    {
        string temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, next);
            file.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}
