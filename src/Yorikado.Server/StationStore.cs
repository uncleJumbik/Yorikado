using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yorikado.Server;

public sealed record Command(Guid OperationId, long ExpectedRevision, string Action,
    Guid? SessionId = null, int? Minutes = null, string? Code = null,
    // Preserve the serialized command fingerprint of pre-tariff receipts.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? TariffRevision = null);

public sealed record StationEvent(DateTimeOffset AtUtc, string Action, int Minutes);

public sealed record Snapshot(string StationId, long Revision, string Status, Guid? SessionId,
    string? Code, int Minutes, DateTimeOffset? StartedAtUtc, DateTimeOffset? EndsAtUtc,
    DateTimeOffset ServerNowUtc, int RemainingSeconds, DateTimeOffset? CodeExpiresAtUtc,
    StationEvent[] Events, bool? StationOnline = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TariffView? Tariff = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ShiftRevision = null);

public sealed record Reply(Snapshot State, bool Replayed);

public sealed class StationException(int statusCode, string error) : Exception(error)
{
    public int StatusCode { get; } = statusCode;
}

// Each station has its own file, revision and receipt history. Publish the new visit and its receipt together,
// and only after the replacement file has been flushed and renamed.
public sealed class StationStore : IDisposable
{
    private sealed record Visit(Guid Id, int Minutes, string? Code, DateTimeOffset? CodeExpiresAtUtc,
        DateTimeOffset? StartedAtUtc, DateTimeOffset? EndsAtUtc);

    internal sealed record Recorded(Guid OperationId, Calculation Snapshot);

    private sealed record State(int Schema, long Revision, Visit? Current,
        Dictionary<Guid, string> Receipts, StationEvent[] Events, string? StationId = null,
        Recorded[]? Calculations = null);

    private readonly object gate = new();
    private readonly TimeProvider clock;
    private readonly string path;
    private readonly FileStream writer;
    private State state;
    private bool disposed;

    internal object SyncRoot => gate;
    // The array is immutable after publication. ShiftBook reads it under the station locks.
    internal Recorded[] History => state.Calculations ?? [];
    internal TariffBook Pricing { get; }
    public string Id { get; }

    public StationStore(string directory, TimeProvider clock, string id = "07")
        : this(directory, clock, id, null) { }

    internal StationStore(string directory, TimeProvider clock, string id, TariffBook? pricing)
    {
        if (!Yorikado.Core.StationOptions.IsValidId(id)) throw new ArgumentOutOfRangeException(nameof(id));
        Id = id;
        this.clock = clock;
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, $"station-{id}.json");
        writer = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            Pricing = pricing ?? new TariffBook(directory);
            state = File.Exists(path)
                ? Decode(File.ReadAllBytes(path), id, Pricing.Read().Revision)
                : new State(2, 0, null, [], [], id, []);
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    private static State Decode(byte[] data, string id, long rateRevision, JsonSerializerOptions? options = null)
    {
        var state = JsonSerializer.Deserialize<State>(data, options) ?? throw new InvalidDataException();
        // Legacy 0.6.0 files had no station ID and belonged exclusively to 07.
        if ((state.StationId ?? "07") != id || state.Schema is not (1 or 2) ||
            state.Revision < 0 || state.Receipts == null || state.Events == null ||
            (state.Schema == 2 && (state.Calculations == null || state.StationId == null)))
            throw new InvalidDataException("Unknown or incomplete station file.");
        // Schema 1 predates prices. Never reconstruct old operations using today's rate.
        var seen = new HashSet<Guid>();
        foreach (var item in state.Calculations ?? [])
        {
            if (item?.Snapshot is not { } entry || entry.StationId != id ||
                entry.Action is not ("issue" or "extend") || entry.Minutes is < 1 or > 720 ||
                entry.AmountKopecks < 0 || entry.TariffRevision > rateRevision || !state.Receipts.ContainsKey(item.OperationId) ||
                !seen.Add(item.OperationId))
                throw new InvalidDataException("Incomplete calculation history.");
        }
        return state;
    }

    // Offline reads must not expire a visit, generate a code or write to the source directory.
    internal static Recorded[] CheckBackup(byte[] data, string id, long rateRevision, JsonSerializerOptions options)
    {
        var image = Decode(data, id, rateRevision, options);
        if (image.Current is { } visit)
        {
            bool issued = visit.Code is { Length: 6 } code && code.All(char.IsAsciiDigit) &&
                visit.CodeExpiresAtUtc != null && visit.StartedAtUtc == null && visit.EndsAtUtc == null;
            bool active = visit.Code == null && visit.CodeExpiresAtUtc == null &&
                visit.StartedAtUtc != null && visit.EndsAtUtc > visit.StartedAtUtc &&
                (visit.EndsAtUtc - visit.StartedAtUtc) == TimeSpan.FromMinutes(visit.Minutes);
            if (visit.Id == Guid.Empty || visit.Minutes <= 0 || !(issued || active))
                throw new InvalidDataException("Invalid visit.");
        }
        if (image.Events.Length > 10 || image.Events.Any(x => x == null) ||
            image.Receipts.Any(r => r.Key == Guid.Empty || r.Value is not { Length: 64 } || !r.Value.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException("Invalid station history.");
        return image.Calculations ?? [];
    }

    public Snapshot Read(bool desk)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            Expire(now);
            return View(desk, now);
        }
    }

    public Calculation[] Operations()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return [.. (state.Calculations ?? []).Select(item => item.Snapshot)];
        }
    }

    public TariffView UpdateTariff(long expectedRevision, int hourlyKopecks)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return Pricing.Update(expectedRevision, hourlyKopecks);
        }
    }

    internal void EnsurePersisted()
    {
        lock (gate)
        {
            if (!File.Exists(path)) Save(state);
        }
    }

    // Never call Read() to reserve a number. That could expire and save a neighbour's visit.
    internal string? ReservedCode
    {
        get { lock (gate) return state.Current?.Code; }
    }

    private static string NewCode(IReadOnlySet<string>? reserved)
    {
        string code;
        do { code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString(); }
        while (reserved?.Contains(code) == true);
        return code;
    }

    public Reply Execute(Command command, bool desk, string? reservedCode = null) =>
        ExecuteReserved(command, desk, reservedCode == null ? null : new HashSet<string> { reservedCode });

    internal Reply ExecuteReserved(Command command, bool desk, IReadOnlySet<string>? reservedCodes)
    {
        lock (gate)
        lock (Pricing.SyncRoot)
        {
            var now = clock.GetUtcNow();
            Expire(now);
            if (command.OperationId == Guid.Empty || command.ExpectedRevision < 0 ||
                !(desk ? command.Action is "issue" or "extend" or "end" : command.Action == "redeem"))
                throw new StationException(400, "invalid_command");

            // Check the receipt first. A retry can arrive after later commands or a restart.
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command)));
            if (state.Receipts.TryGetValue(command.OperationId, out var saved))
            {
                if (saved != fingerprint) throw new StationException(409, "operation_conflict");
                return new Reply(View(desk, now), true);
            }

            var visit = state.Current;
            if (command.ExpectedRevision != state.Revision || command.SessionId != visit?.Id)
                throw new StationException(409, "stale_state");
            if ((command.Action is "issue" or "extend" ? command.Minutes is not (>= 1 and <= 720) : command.Minutes != null)
                || (command.Action != "redeem" && command.Code != null))
                throw new StationException(400, "invalid_command");

            int minutes = command.Minutes ?? 0;
            Visit? next = command.Action switch
            {
                "issue" when visit == null => new Visit(Guid.NewGuid(), minutes,
                    NewCode(reservedCodes), now.AddMinutes(5), null, null),
                "redeem" when visit?.Code != null => visit.Code == command.Code
                    ? visit with { StartedAtUtc = now, EndsAtUtc = now.AddMinutes(visit.Minutes), Code = null, CodeExpiresAtUtc = null }
                    : throw new StationException(400, "invalid_code"),
                "extend" when visit?.EndsAtUtc is { } end => visit with
                    { Minutes = checked(visit.Minutes + minutes), EndsAtUtc = end.AddMinutes(minutes) },
                "end" when visit != null => null,
                _ => throw new StationException(409, "wrong_phase")
            };

            var calculation = command.Action is "issue" or "extend"
                ? new Recorded(command.OperationId, Pricing.Confirm(Id, command, now)) : null;
            var receipts = new Dictionary<Guid, string>(state.Receipts) { [command.OperationId] = fingerprint };
            string action = command.Action == "end" && visit?.Code != null ? "cancelled" : command.Action;
            Commit(next, receipts, new StationEvent(now, action, minutes), calculation);
            return new Reply(View(desk, now), false);
        }
    }

    private void Expire(DateTimeOffset now)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var visit = state.Current;
        if ((visit?.EndsAtUtc ?? visit?.CodeExpiresAtUtc) is { } deadline && now >= deadline)
            Commit(null, state.Receipts, new StationEvent(deadline, visit!.Code == null ? "expired" : "code_expired", 0));
    }

    private Snapshot View(bool desk, DateTimeOffset now)
    {
        var visit = state.Current;
        var phase = visit == null ? "free" : visit.Code == null ? "active" : "issued";
        int left = visit?.EndsAtUtc is { } end ? (int)Math.Ceiling((end - now).TotalSeconds) : 0;
        return new Snapshot(Id, state.Revision, phase, visit?.Id, desk ? visit?.Code : null,
            visit?.Minutes ?? 0, visit?.StartedAtUtc, visit?.EndsAtUtc, now, left, visit?.CodeExpiresAtUtc,
            desk ? [.. state.Events] : [], Tariff: desk ? Pricing.Read() : null);
    }

    private void Commit(Visit? current, Dictionary<Guid, string> receipts, StationEvent entry, Recorded? recorded = null)
    {
        Recorded[] history = state.Calculations ?? [];
        // Visit, receipt and calculation become visible in the same file replacement.
        Save(new State(2, checked(state.Revision + 1), current, receipts,
            [entry, .. state.Events.Take(9)], Id, recorded == null ? history : [recorded, .. history]));
    }

    private void Save(State next)
    {
        AtomicJson.Save(path, next);
        state = next;
    }

    public void Dispose()
    {
        lock (gate)
        {
            writer.Dispose();
            disposed = true;
        }
    }
}
