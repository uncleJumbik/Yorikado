using System.Text.Json;

namespace Yorikado.Server;

public sealed record ShiftCommand(Guid OperationId, long ExpectedRevision, string Action, int? ExpectedCount = null);
public sealed record ShiftRow(string StationId, string Action, int Count, long Minutes, long AmountKopecks);
public sealed record ShiftReport(int Number, DateTimeOffset? OpenedAtUtc, DateTimeOffset? ClosedAtUtc,
    ShiftRow[] Rows, int Count, long Minutes, long AmountKopecks, Calculation[] Entries);
public sealed record ShiftView(long Revision, int? ActiveNumber, int LastNumber, ShiftReport? Report);

// Mark the ends of the existing append-only calculation histories, never copy or reprice them.
// Boundaries alternate open / close. Their position also identifies the expected command revision.
internal sealed class ShiftBook
{
    private sealed record Cursor(int Count, Guid? LastId);
    private sealed record Boundary(Guid OperationId, DateTimeOffset AtUtc, Dictionary<string, Cursor> Positions)
    {
        public int CountFor(string id) => Positions.GetValueOrDefault(id)?.Count ?? 0;
        public int Total() => Positions.Values.Sum(position => position.Count);
    }
    private sealed record Journal(int Schema, Boundary[] Marks);

    // Keep the original file representation for 07 and the default 07/08 pair.
    private sealed record LegacyBoundary(Guid OperationId, DateTimeOffset AtUtc, Cursor Seven, Cursor? Eight)
    {
        internal Boundary Upgrade()
        {
            var positions = new Dictionary<string, Cursor> { ["07"] = Seven };
            if (Eight != null) positions["08"] = Eight;
            return new Boundary(OperationId, AtUtc, positions);
        }
    }
    private sealed record LegacyJournal(int Schema, LegacyBoundary[] Marks);

    private readonly StationStore[] stores;
    private readonly bool legacy;
    private readonly TimeProvider clock;
    private readonly string path;
    private volatile Boundary[] marks;
    internal int Revision => marks.Length;

    internal ShiftBook(string directory, TimeProvider clock, IEnumerable<StationStore> roster)
    {
        stores = roster.ToArray();
        legacy = StationRoster.Legacy(stores.Select(s => s.Id).ToArray());
        this.clock = clock;
        path = Path.Combine(directory, "shifts.json");
        marks = File.Exists(path) ? Decode(File.ReadAllBytes(path), stores.ToDictionary(s => s.Id, s => s.History)) : [];
    }

    internal static void CheckBackup(byte[] data, Dictionary<string, StationStore.Recorded[]> histories,
        JsonSerializerOptions options) => Decode(data, histories, options);

    private static Boundary[] Decode(byte[] data, Dictionary<string, StationStore.Recorded[]> histories,
        JsonSerializerOptions? options = null)
    {
        using var document = JsonDocument.Parse(data);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Schema", out var schema) ||
            schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version))
            throw new InvalidDataException("Unknown shift file.");
        Boundary[] result;
        if (version == 1)
        {
            var old = root.Deserialize<LegacyJournal>(options);
            if (old?.Marks == null || old.Marks.Any(mark => mark?.Seven == null)) throw new InvalidDataException();
            result = old.Marks.Select(mark => mark.Upgrade()).ToArray();
        }
        else if (version == 2)
            result = root.Deserialize<Journal>(options)?.Marks ?? throw new InvalidDataException();
        else throw new InvalidDataException("Unknown shift format.");

        var seen = new HashSet<Guid>();
        Boundary? previous = null;
        foreach (var mark in result)
        {
            // A pre-enrollment mark may cover only 07. Once enrolled the whole roster is required.
            if (mark?.Positions == null || mark.AtUtc == default || mark.OperationId == Guid.Empty ||
                !seen.Add(mark.OperationId) || !mark.Positions.ContainsKey("07") ||
                (mark.Positions.Count != 1 && mark.Positions.Count != histories.Count) ||
                mark.Positions.Count < (previous?.Positions.Count ?? 0))
                throw new InvalidDataException("Shift file does not match the roster.");
            foreach (var (id, position) in mark.Positions)
                if (position == null || !histories.TryGetValue(id, out var history) ||
                    !Matches(history, position, previous?.Positions.GetValueOrDefault(id)))
                    throw new InvalidDataException("Shift file does not match station history.");
            previous = mark;
        }
        return result;
    }

    private static bool Matches(StationStore.Recorded[] history, Cursor cursor, Cursor? previous)
    {
        return cursor.Count >= (previous?.Count ?? 0) && cursor.Count <= history.Length &&
            (cursor.Count == 0 ? cursor.LastId == null : history[^cursor.Count].OperationId == cursor.LastId);
    }

    private static Cursor Position(StationStore store)
    {
        var history = store.History;
        return new Cursor(history.Length, history.FirstOrDefault()?.OperationId);
    }

    // Always acquire the primary lock first and the other locks in stable ID order. Station writes hold their own lock through the file replacement.
    // No station Read() here: shift actions must never expire a code or update a guest's clock.
    internal ShiftView Access(int? number = null, ShiftCommand? command = null)
    {
        return WithLocks(0);

        ShiftView WithLocks(int index)
        {
            if (index < stores.Length)
            {
                lock (stores[index].SyncRoot) return WithLocks(index + 1);
            }
            if (command != null) Apply(command);
            int last = (marks.Length + 1) / 2;
            if (number < 0 || number > last) throw new StationException(404, "unknown_shift");
            int? active = marks.Length % 2 == 1 ? last : null;
            var report = number == null && last == 0 ? null : Report(number ?? last);
            return new ShiftView(marks.Length, active, last, report);
        }
    }

    private void Apply(ShiftCommand command)
    {
        bool open = command.Action == "open";
        if (command.OperationId == Guid.Empty || command.ExpectedRevision < 0 ||
            command.Action is not ("open" or "close") ||
            (open ? command.ExpectedCount != null : command.ExpectedCount is null or < 0))
            throw new StationException(400, "invalid_shift_command");

        int index = Array.FindIndex(marks, mark => mark.OperationId == command.OperationId);
        if (index >= 0)
        {
            if (command.ExpectedRevision != index || open != (index % 2 == 0) ||
                (!open && command.ExpectedCount != marks[index].Total() - marks[index - 1].Total()))
                throw new StationException(409, "operation_conflict");
            return;
        }
        if (command.ExpectedRevision != marks.Length || open != (marks.Length % 2 == 0))
            throw new StationException(409, "stale_shift");

        var next = new Boundary(command.OperationId, clock.GetUtcNow(), stores.ToDictionary(s => s.Id, Position));
        // A second tab may have confirmed more operations since the operator reviewed the total.
        if (!open && command.ExpectedCount != next.Total() - marks[^1].Total())
            throw new StationException(409, "shift_changed");
        Boundary[] updated = [.. marks, next];
        if (legacy)
            AtomicJson.Save(path, new LegacyJournal(1, updated.Select(m =>
                new LegacyBoundary(m.OperationId, m.AtUtc, m.Positions["07"], m.Positions.GetValueOrDefault("08"))).ToArray()));
        else
            AtomicJson.Save(path, new Journal(2, updated));
        marks = updated;
    }

    private ShiftReport Report(int number)
    {
        int start = (number - 1) * 2;
        var opened = number == 0 ? null : marks[start];
        var closed = number == 0 || start + 1 >= marks.Length ? null : marks[start + 1];
        var entries = new List<Calculation>();
        var rows = new List<ShiftRow>();

        void Include(StationStore store)
        {
            string id = store.Id;
            var history = store.History;
            int first = entries.Count;
            void Append(int from, int to)
            {
                // Storage is newest first. Cursors count forward from the oldest item.
                for (int i = from; i < to; i++) entries.Add(history[^(i + 1)].Snapshot);
            }
            if (opened != null)
                Append(opened.CountFor(id), closed?.CountFor(id) ?? history.Length);
            else
            {
                // Report zero collects only the gaps before, between and after shifts.
                int from = 0;
                for (int i = 0; i < marks.Length; i += 2)
                {
                    Append(from, marks[i].CountFor(id));
                    from = i + 1 < marks.Length ? marks[i + 1].CountFor(id) : history.Length;
                }
                Append(from, history.Length);
            }
            foreach (string action in new[] { "issue", "extend" })
            {
                var group = entries.Skip(first).Where(item => item.Action == action);
                rows.Add(new ShiftRow(id, action, group.Count(), group.Sum(x => (long)x.Minutes),
                    group.Sum(x => x.AmountKopecks)));
            }
        }

        // A later enrollment must not add rows to a closed single-station report.
        foreach (var store in stores)
            if (closed == null || closed.Positions.ContainsKey(store.Id)) Include(store);
        return new ShiftReport(number, opened?.AtUtc, closed?.AtUtc, [.. rows], entries.Count,
            rows.Sum(x => x.Minutes), rows.Sum(x => x.AmountKopecks), [.. entries]);
    }
}
