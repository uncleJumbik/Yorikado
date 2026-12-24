using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Yorikado.Server;

int assertions = 0, scenarios = 0;

void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string? expression = null)
{
    assertions++;
    if (!ok) throw new InvalidOperationException($"Assertion failed: {expression}");
}

void Run(string name, Action<string, TestClock> test)
{
    var directory = Directory.CreateTempSubdirectory("yorikado-station-");
    try { test(directory.FullName, new TestClock()); }
    finally { directory.Delete(recursive: true); }
    scenarios++;
    Console.WriteLine($"PASS  {name}");
}

static Command Issue(Snapshot s, int minutes) => new(Guid.NewGuid(), s.Revision, "issue", Minutes: minutes);
static Command Redeem(Snapshot s) => new(Guid.NewGuid(), s.Revision, "redeem", s.SessionId, Code: s.Code);
static Command Extend(Snapshot s, int minutes) => new(Guid.NewGuid(), s.Revision, "extend", s.SessionId, minutes);
static Command End(Snapshot s) => new(Guid.NewGuid(), s.Revision, "end", s.SessionId);

void SameState(Snapshot a, Snapshot b)
{
    Check(a.StationId == b.StationId && a.Revision == b.Revision && a.Status == b.Status);
    Check(a.SessionId == b.SessionId && a.Code == b.Code && a.Minutes == b.Minutes);
    Check(a.StartedAtUtc == b.StartedAtUtc && a.EndsAtUtc == b.EndsAtUtc);
    Check(a.ServerNowUtc == b.ServerNowUtc && a.RemainingSeconds == b.RemainingSeconds);
}

void Reject(StationStore store, Command command, bool desk, int? status = null)
{
    var before = store.Read(true);
    var operations = store.Operations();
    try { store.Execute(command, desk); }
    catch (StationException error)
    {
        Check(status == null ? error.StatusCode is 400 or 409 : error.StatusCode == status);
        SameState(before, store.Read(true));
        Check(store.Operations().SequenceEqual(operations));
        return;
    }
    throw new InvalidOperationException($"Unexpected success for {command.Action}, desk={desk}");
}

void Replay(StationStore store, Command command, bool desk)
{
    var before = store.Read(desk);
    var operations = store.Operations();
    var result = store.Execute(command, desk);
    Check(result.Replayed);
    SameState(before, result.State);
    SameState(before, store.Read(desk));
    Check(store.Operations().SequenceEqual(operations));
}

Run("Roles, code visibility, validation and stale commands", (path, clock) =>
{
    using var store = new StationStore(path, clock);
    var free = store.Read(true);
    Check(!string.IsNullOrWhiteSpace(free.StationId) && free.Status == "free" && free.SessionId == null);
    Reject(store, Issue(free, 0), true, 400);
    Reject(store, Issue(free, 721), true, 400);
    var issue = Issue(free, 1);
    Reject(store, issue, false, 400);
    var ticket = store.Execute(issue, true).State;
    Check(ticket.Status == "issued" && ticket.SessionId != null && ticket.Minutes == 1);
    Check(ticket.Code is { Length: 6 } code && code.All(char.IsAsciiDigit));
    var guest = store.Read(false);
    Check(guest.Code == null && guest.SessionId == ticket.SessionId);
    Reject(store, issue, false, 400);
    Reject(store, Issue(ticket, 30), true);
    Reject(store, Extend(ticket, 1), true);

    var redeem = Redeem(ticket);
    Reject(store, redeem, true, 400);
    Reject(store, redeem with { OperationId = Guid.NewGuid(), Code = ticket.Code == "123456" ? "654321" : "123456" }, false);
    Reject(store, redeem with { OperationId = Guid.NewGuid(), SessionId = Guid.NewGuid() }, false);
    clock.Advance(299);
    var active = store.Execute(redeem, false).State;
    Check(active.Status == "active" && active.SessionId == ticket.SessionId && active.Code == null);
    Check(active.StartedAtUtc == clock.GetUtcNow() && active.EndsAtUtc == clock.GetUtcNow().AddMinutes(1));
    Check(active.RemainingSeconds == 60 && store.Read(true).Code == null);
    Reject(store, Extend(active, 5), false, 400);
    Reject(store, End(active), false, 400);
    Reject(store, Extend(active, 0), true, 400);
    Reject(store, Extend(active, 721), true, 400);
    Reject(store, Extend(active, 5) with { ExpectedRevision = ticket.Revision }, true, 409);
    Reject(store, End(active) with { SessionId = Guid.NewGuid() }, true);
    var end = End(active);
    Check(store.Execute(end, true).State.Status == "free");
    Replay(store, end, true);
});

Run("Code expires at five minutes and an issued ticket can be cancelled", (path, clock) =>
{
    using var store = new StationStore(path, clock);
    var issue = Issue(store.Read(true), 720);
    var ticket = store.Execute(issue, true).State;
    Check(ticket.Minutes == 720);
    clock.Advance(299);
    Check(store.Read(true).Code == ticket.Code);
    clock.Advance(1);
    var free = store.Read(true);
    Check(free.Status == "free" && free.Code == null && free.SessionId == null);
    Reject(store, Redeem(ticket), false);
    Replay(store, issue, true);
    var next = store.Execute(Issue(free, 10), true).State;
    Check(next.SessionId != ticket.SessionId);
    Check(store.Execute(End(next), true).State.Status == "free");
    Reject(store, Redeem(next), false);
});

Run("Restart keeps tickets, deadlines and operation IDs, not stale replies", (path, clock) =>
{
    Command issue, redeem, extend;
    Snapshot issued, extended;
    using (var first = new StationStore(path, clock))
    {
        issue = Issue(first.Read(true), 10);
        issued = first.Execute(issue, true).State;
    }
    using (var second = new StationStore(path, clock))
    {
        SameState(issued, second.Read(true));
        clock.Advance(35);
        redeem = Redeem(issued);
        var active = second.Execute(redeem, false).State;
        clock.Advance(17);
        extend = Extend(active, 5);
        extended = second.Execute(extend, true).State;
        Check(extended.EndsAtUtc == active.EndsAtUtc?.AddMinutes(5) && extended.RemainingSeconds == 883);
    }
    clock.Advance(12);
    using var restored = new StationStore(path, clock);
    var current = restored.Read(false);
    Check(current.Status == "active" && current.Revision == extended.Revision && current.SessionId == issued.SessionId);
    Check(current.EndsAtUtc == extended.EndsAtUtc && current.ServerNowUtc == clock.GetUtcNow() && current.RemainingSeconds == 871);
    Replay(restored, issue, true);
    Replay(restored, redeem, false);
    Replay(restored, extend, true);
    Reject(restored, extend with { Minutes = 6 }, true, 409);
    clock.Advance(870);
    Check(restored.Read(true).RemainingSeconds == 1);
    clock.Advance(1);
    var free = restored.Read(false);
    Check(free.Status == "free" && free.SessionId == null && free.RemainingSeconds == 0);
    Replay(restored, extend, true);
});

// Both callers reach the barrier before either can write. The winner is unspecified.
static (A, B) RaceWriters<A, B>(Func<A> first, Func<B> second)
{
    using var gate = new Barrier(2);
    T Start<T>(Func<T> write)
    {
        if (!gate.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Second writer did not arrive.");
        return write();
    }
    var worker = Task.Run(() => Start(first));
    var caller = Start(second);
    return (worker.GetAwaiter().GetResult(), caller);
}

static (Reply? Result, int? Error)[] Race(StationStore store, Command first, Command second, bool desk = true)
{
    (Reply?, int?) Submit(Command command)
    {
        try { return (store.Execute(command, desk), null); }
        catch (StationException error) { return (null, error.StatusCode); }
    }
    var (a, b) = RaceWriters(() => Submit(first), () => Submit(second));
    return [a, b];
}

Run("Two simultaneous redemptions start only one visit", (path, clock) =>
{
    using var store = new StationStore(path, clock);
    var ticket = store.Execute(Issue(store.Read(true), 60), true).State;
    var results = Race(store, Redeem(ticket), Redeem(ticket), false);
    Check(results.Count(r => r.Result is { Replayed: false }) == 1);
    Check(results.Count(r => r.Error == 409) == 1);
    var active = store.Read(true);
    Check(active.Status == "active" && active.Revision == ticket.Revision + 1);
    Check(active.Events.Count(e => e.Action == "redeem") == 1);
    Check(active.Code == null && active.SessionId == ticket.SessionId && active.RemainingSeconds == 3600);
});

Run("One writer and no in-memory commit after a failed save", (path, clock) =>
{
    using var store = new StationStore(path, clock);
    bool busy = false;
    try { using var other = new StationStore(path, clock); }
    catch (IOException) { busy = true; }
    Check(busy);
    var free = store.Read(true);
    var issue = Issue(free, 60);
    var blocker = Directory.CreateDirectory(Path.Combine(path, "station-07.json.tmp"));
    bool failed = false;
    try { store.Execute(issue, true); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
    Check(failed);
    SameState(free, store.Read(true));
    Check(store.Operations().Length == 0);
    blocker.Delete();
    var saved = store.Execute(issue, true);
    Check(!saved.Replayed && saved.State.Status == "issued");
    Check(store.Operations() is [{ Action: "issue", AmountKopecks: 18000 }]);
});

Run("Concurrent extensions commit once per revision", (path, clock) =>
{
    using var store = new StationStore(path, clock);
    var ticket = store.Execute(Issue(store.Read(true), 10), true).State;
    var active = store.Execute(Redeem(ticket), false).State;
    var add = Extend(active, 2);
    var retries = Race(store, add, add);
    Check(retries.Count(r => r.Result is { Replayed: false }) == 1);
    Check(retries.Count(r => r.Result is { Replayed: true }) == 1);
    var updated = store.Read(true);
    Check(updated.Revision == active.Revision + 1 && updated.RemainingSeconds == 720);
    var competing = Race(store, Extend(updated, 3), Extend(updated, 3));
    Check(competing.Count(r => r.Result is { Replayed: false }) == 1);
    Check(competing.Count(r => r.Error == 409) == 1);
    var final = store.Read(true);
    Check(final.Revision == updated.Revision + 1 && final.RemainingSeconds == 900);
    Check(store.Operations().Count(o => o.Action == "extend") == 2);
});

Run("Only confirmed prices are recorded and retries keep their original price", (path, clock) =>
{
    var issuedAt = clock.GetUtcNow();
    Command issue, extend;
    using (var store = new StationStore(path, clock))
    {
        var free = store.Read(true);
        var initial = free.Tariff!;
        Check(initial is { Name: "Тестовый", Revision: 1, HourlyKopecks: 18000 });
        Check(initial.Quotes.Single(q => q.Minutes == 60).AmountKopecks == 18000);
        Check(store.Read(false).Tariff == null);
        void RejectRate(long revision, int hourly, int status)
        {
            try { store.UpdateTariff(revision, hourly); }
            catch (StationException error) when (error.StatusCode == status) { return; }
            throw new InvalidOperationException("Unexpected tariff update.");
        }
        RejectRate(1, 0, 400);
        RejectRate(1, 100_000_000, 400);
        issue = Issue(free, 60);
        var ticket = store.Execute(issue, true).State;
        var active = store.Execute(Redeem(ticket), false).State;
        Check(active.Tariff == null);
        var rate = store.UpdateTariff(1, 24151);
        Check(rate is { Revision: 2, HourlyKopecks: 24151 });
        Check(rate.Quotes.Single(q => q.Minutes == 30).AmountKopecks == 12076);
        RejectRate(1, 20000, 409);
        Check(initial.HourlyKopecks == 18000 && initial.Quotes.Single(q => q.Minutes == 30).AmountKopecks == 9000);
        Replay(store, issue, true);
        Reject(store, issue with { TariffRevision = 2 }, true, 409);
        clock.Advance(10);
        extend = Extend(store.Read(true), 30) with { TariffRevision = rate.Revision };
        Reject(store, extend with { TariffRevision = null }, true, 409);
        Reject(store, extend with { TariffRevision = 1 }, true, 409);
        Check(store.Execute(extend, true).State.EndsAtUtc == active.EndsAtUtc?.AddMinutes(30));
        Check(store.UpdateTariff(2, 1).Revision == 3);
    }
    using var restored = new StationStore(path, clock);
    Check(restored.Read(true).Tariff is { Revision: 3, HourlyKopecks: 1 });
    Replay(restored, issue, true);
    Replay(restored, extend, true);
    Reject(restored, extend with { TariffRevision = 3 }, true, 409);
    var freeAgain = restored.Execute(End(restored.Read(true)), true).State;
    var operations = restored.Operations();
    Check(operations is [
        { StationId: "07", Action: "extend", Minutes: 30, TariffName: "Тестовый", TariffRevision: 2,
          HourlyKopecks: 24151, AmountKopecks: 12076 },
        { StationId: "07", Action: "issue", Minutes: 60, TariffName: "Тестовый", TariffRevision: 1,
          HourlyKopecks: 18000, AmountKopecks: 18000 }]);
    Check(operations[0].AtUtc == issuedAt.AddSeconds(10) && operations[1].AtUtc == issuedAt);
    var next = Issue(freeAgain, 720);
    Reject(restored, next, true, 409);
    Reject(restored, next with { TariffRevision = 2 }, true, 409);
    var highest = restored.UpdateTariff(3, 99_999_999);
    restored.Execute(next with { TariffRevision = highest.Revision }, true);
    Check(restored.Operations()[0].AmountKopecks == 1_199_999_988);
});

Run("Legacy retries stay unpriced and all later calculations survive the ten-event limit", (path, clock) =>
{
    var issue = new Command(Guid.NewGuid(), 0, "issue", Minutes: 60);
    // Schema 1 fingerprinted exactly six command fields, including nulls.
    var legacy = new { issue.OperationId, issue.ExpectedRevision, issue.Action, issue.SessionId, issue.Minutes, issue.Code };
    string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(legacy)));
    var now = clock.GetUtcNow();
    File.WriteAllBytes(Path.Combine(path, "station-07.json"), JsonSerializer.SerializeToUtf8Bytes(new
    {
        Schema = 1, StationId = "07", Revision = 1,
        Current = new { Id = Guid.NewGuid(), Minutes = 60, Code = "123456", CodeExpiresAtUtc = now.AddMinutes(5) },
        Receipts = new Dictionary<Guid, string> { [issue.OperationId] = fingerprint },
        Events = new[] { new StationEvent(now, "issue", 60) }
    }));
    using (var store = new StationStore(path, clock))
    {
        Replay(store, issue, true);
        Check(store.Operations().Length == 0);
        var active = store.Execute(Redeem(store.Read(true)), false).State;
        for (int minutes = 1; minutes <= 12; minutes++)
        {
            clock.Advance(1);
            active = store.Execute(Extend(active, minutes), true).State;
        }
        store.Execute(End(active), true);
    }
    using var restored = new StationStore(path, clock);
    Replay(restored, issue, true);
    Check(restored.Read(true) is { Status: "free", Events.Length: 10 });
    var history = restored.Operations();
    Check(history.Length == 12);
    for (int i = 0; i < history.Length; i++)
    {
        int minutes = 12 - i;
        Check(history[i].Action == "extend" && history[i].Minutes == minutes);
        Check(history[i].AtUtc == now.AddSeconds(minutes) && history[i].AmountKopecks == minutes * 300);
    }
});

Run("Two stations share tariff changes and keep separate calculations during confirmation", (path, clock) =>
{
    StationSet.Setup(path, clock);
    using var pair = new StationSet(path, clock);
    var seven = pair.Stores.Single(s => s.Id == "07");
    var eight = pair.Stores.Single(s => s.Id == "08");
    var free = eight.Read(true);
    var original = Issue(free, 30) with { TariffRevision = free.Tariff!.Revision };
    var (rate, accepted) = RaceWriters(() => seven.UpdateTariff(1, 24151), () =>
    {
        try { return !pair.Execute(eight, original, true).Replayed; }
        catch (StationException error) when (error.StatusCode == 409) { return false; }
    });
    Check(eight.Read(true).Tariff is { Revision: 2, HourlyKopecks: 24151 });
    Check(seven.Operations().Length == 0);
    if (accepted)
    {
        Check(eight.Read(true).Status == "issued");
        Check(eight.Operations() is [{ StationId: "08", TariffRevision: 1, AmountKopecks: 9000 }]);
    }
    else
    {
        SameState(free, eight.Read(true));
        Check(eight.Operations().Length == 0);
        pair.Execute(eight, original with { TariffRevision = rate.Revision }, true);
        Check(eight.Operations() is [{ StationId: "08", TariffRevision: 2, AmountKopecks: 12076 }]);
    }
    pair.Execute(seven, Issue(seven.Read(true), 60) with { TariffRevision = rate.Revision }, true);
    Check(seven.Operations() is [{ StationId: "07", TariffRevision: 2, AmountKopecks: 24151 }]);
    Check(eight.Operations() is [{ StationId: "08" }]);
});

Run("Paired stores scope codes, receipts, deadlines and history to their station", (path, clock) =>
{
    StationSet.Setup(path, clock);
    Snapshot extended;
    Command extend;
    using (var pair = new StationSet(path, clock))
    {
        Check(pair.Paired);
        var seven = pair.Stores.Single(s => s.Id == "07");
        var eight = pair.Stores.Single(s => s.Id == "08");
        var operation = Issue(seven.Read(true), 1);
        var first = Task.Run(() => pair.Execute(seven, operation, true).State);
        var second = Task.Run(() => pair.Execute(eight, operation with { Minutes = 10 }, true).State);
        Task.WaitAll(first, second);
        var a = first.Result;
        var b = second.Result;
        Check(a.StationId == "07" && b.StationId == "08");
        Check(a.Code != b.Code && a.SessionId != b.SessionId);
        Check(a.Minutes == 1 && b.Minutes == 10 && a.Revision == 1 && b.Revision == 1);
        Reject(seven, Redeem(a) with { Code = b.Code }, false, 400);
        Reject(eight, Redeem(a), false, 409);
        var shortVisit = pair.Execute(seven, Redeem(a), false).State;
        var longVisit = pair.Execute(eight, Redeem(b), false).State;
        extend = Extend(longVisit, 30);
        Reject(seven, extend, true, 409);
        extended = pair.Execute(eight, extend, true).State;
        Check(extended.EndsAtUtc == longVisit.EndsAtUtc?.AddMinutes(30));
        SameState(shortVisit, seven.Read(false));
        Check(seven.Read(true).Events.Length == 2 && eight.Read(true).Events.Length == 3);
    }
    clock.Advance(61);
    using var restored = new StationSet(path, clock);
    var free = restored.Stores.Single(s => s.Id == "07").Read(true);
    Check(free.Status == "free" && free.Events.First().Action == "expired");
    var other = restored.Stores.Single(s => s.Id == "08");
    var active = other.Read(true);
    Check(active.SessionId == extended.SessionId && active.EndsAtUtc == extended.EndsAtUtc);
    Check(active.RemainingSeconds == 2339 && active.Revision == extended.Revision);
    Replay(other, extend, true);
    Check(restored.Execute(other, End(active), true).State.Status == "free");
    SameState(free, restored.Stores.Single(s => s.Id == "07").Read(true));
});

Run("Issuing on 07 cannot expire or write station 08", (path, clock) =>
{
    StationSet.Setup(path, clock);
    using var pair = new StationSet(path, clock);
    var seven = pair.Stores.Single(s => s.Id == "07");
    var eight = pair.Stores.Single(s => s.Id == "08");
    var issued = pair.Execute(eight, Issue(eight.Read(true), 10), true).State;
    string file = Path.Combine(path, "station-08.json");
    var original = File.ReadAllBytes(file);
    clock.Advance(301);
    var next = pair.Execute(seven, Issue(seven.Read(true), 60), true).State;
    Check(next.Status == "issued" && next.Code != issued.Code);
    Check(original.SequenceEqual(File.ReadAllBytes(file)));
    var expired = eight.Read(true);
    Check(expired.Status == "free" && expired.Revision == issued.Revision + 1);
});

Run("Invalid station lists fail before setup creates any files", (path, clock) =>
{
    string[][] invalid =
    [
        ["07"], ["01", "99"], ["07", "07"], ["07", "11", "11"],
        ["07", "00"], ["07", "1"], ["07", "100"], ["07", " 1"], ["07", "A1"],
        ["07", "\u0661\u0662"], ["07", "08", "09", "10", "11", "12"]
    ];
    foreach (var ids in invalid)
    {
        bool refused = false;
        try { StationSet.Setup(path, clock, ids); }
        catch (ArgumentException) { refused = true; }
        Check(refused);
        Check(!Directory.EnumerateFileSystemEntries(path).Any());
    }
});

void MustRefuseStart(string path, TestClock clock)
{
    bool refused = false;
    try { using var stations = new StationSet(path, clock); }
    catch (InvalidDataException) { refused = true; }
    Check(refused);
}

Run("Offline enrollment preserves 07 and refuses anonymous fallback on incomplete data", (path, clock) =>
{
    using (var single = new StationSet(path, clock))
    {
        var seven = single.Stores.Single();
        Check(!single.Paired && seven.Id == "07");
        single.Execute(seven, Issue(seven.Read(true), 60), true);
        bool busy = false;
        try { StationSet.Setup(path, clock); }
        catch (IOException) { busy = true; }
        Check(busy);
    }
    string file = Path.Combine(path, "station-07.json");
    byte[] original = File.ReadAllBytes(file);
    StationSet.Setup(path, clock);
    Check(File.ReadAllBytes(file).SequenceEqual(original));
    string eight = Path.Combine(path, "station-08.json");
    string config = Path.Combine(path, "stations.json");
    File.Move(config, config + ".saved");
    MustRefuseStart(path, clock);
    File.Move(config + ".saved", config);
    File.Move(eight, eight + ".saved");
    MustRefuseStart(path, clock);
    File.Copy(file, eight);
    MustRefuseStart(path, clock);
    Check(File.ReadAllBytes(file).SequenceEqual(original));
});

Run("Explicit 07 and 11 enrollment omits 08 and detects missing data after profile export", (path, clock) =>
{
    StationSet.Setup(path, clock, "11", "07");
    var profiles = Path.Combine(path, "profiles");
    foreach (var folder in new[] { path, profiles })
        Check(Directory.GetFiles(folder, "station-*.json").Select(Path.GetFileName).Order()
            .SequenceEqual(["station-07.json", "station-11.json"]));

    // Exported profiles cannot serve as the only evidence of a multi-station installation.
    Directory.Move(profiles, Path.Combine(path, "exported"));
    foreach (var name in new[] { "station-11.json", "stations.json" })
    {
        var file = Path.Combine(path, name);
        File.Move(file, file + ".saved");
        MustRefuseStart(path, clock);
        Check(!File.Exists(file));
        File.Move(file + ".saved", file);
    }
    using var stations = new StationSet(path, clock);
    Check(stations.Paired && stations.Stores.Select(s => s.Id).SequenceEqual(["07", "11"]));
    var report = stations.ReadShift(0).Report!;
    Check(report.Rows.Length == 4 && report.Rows.All(r => r.StationId is "07" or "11"));
});

void RejectShift(StationSet stations, ShiftCommand command, int status)
{
    var before = JsonSerializer.Serialize(stations.ReadShift());
    try { stations.ChangeShift(command); }
    catch (StationException error)
    {
        Check(error.StatusCode == status);
        Check(JsonSerializer.Serialize(stations.ReadShift()) == before);
        return;
    }
    throw new InvalidOperationException($"Unexpected success for shift {command.Action}");
}

void CheckRow(ShiftReport report, string station, string action, int count, long minutes, long amount)
{
    var row = report.Rows.Single(r => r.StationId == station && r.Action == action);
    Check(row.Count == count && row.Minutes == minutes && row.AmountKopecks == amount);
}

Run("Five simultaneous issues share an operation ID but keep distinct visits and shift rows", (path, clock) =>
{
    StationSet.Setup(path, clock, "42", "99", "01", "07", "11");
    string[] ids = ["07", "01", "11", "42", "99"];
    int[] minutes = [10, 20, 30, 40, 50];
    int extended = Array.IndexOf(ids, "42");
    var operationId = Guid.NewGuid();
    Command IssueFor(int index) => new(operationId, 0, "issue", Minutes: minutes[index]);

    void CheckClosed(ShiftView view)
    {
        Check(view is { Revision: 2, ActiveNumber: null, LastNumber: 1,
            Report: { Number: 1, ClosedAtUtc: not null, Rows.Length: 10, Entries.Length: 6,
                      Count: 6, Minutes: 155, AmountKopecks: 46500 } });
        for (int i = 0; i < ids.Length; i++)
        {
            CheckRow(view.Report!, ids[i], "issue", 1, minutes[i], minutes[i] * 300);
            int count = i == extended ? 1 : 0;
            CheckRow(view.Report!, ids[i], "extend", count, count * 5, count * 1500);
        }
    }

    var active = new Snapshot[ids.Length];
    using (var stations = new StationSet(path, clock))
    {
        var stores = stations.Stores.ToArray();
        Check(stores.Select(s => s.Id).SequenceEqual(ids));
        stations.ChangeShift(new ShiftCommand(Guid.NewGuid(), 0, "open"));
        using var gate = new Barrier(stores.Length);
        var tasks = stores.Select((store, i) => Task.Factory.StartNew(() =>
        {
            if (!gate.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Missing issue writer.");
            return stations.Execute(store, IssueFor(i), true);
        }, TaskCreationOptions.LongRunning)).ToArray();
        var issued = Task.WhenAll(tasks).GetAwaiter().GetResult();
        Check(issued.All(r => !r.Replayed && r.State is { Status: "issued", Code.Length: 6, SessionId: not null }));
        Check(issued.Select(r => r.State.Code).Distinct().Count() == ids.Length);
        Check(issued.Select(r => r.State.SessionId).Distinct().Count() == ids.Length);
        for (int i = 0; i < stores.Length; i++)
        {
            var ticket = issued[i].State;
            Check(ticket.StationId == ids[i] && ticket.Minutes == minutes[i] && stores[i].Read(false).Code == null);
            var other = issued[(i + 1) % stores.Length].State;
            Reject(stores[i], Redeem(ticket) with { Code = other.Code }, false, 400);
            active[i] = stations.Execute(stores[i], Redeem(ticket), false).State;
            Check(active[i].SessionId == ticket.SessionId && active[i].EndsAtUtc == clock.GetUtcNow().AddMinutes(minutes[i]));
        }
        var add = Extend(active[extended], 5);
        active[extended] = stations.Execute(stores[extended], add, true).State;
        Check(active[extended].EndsAtUtc == clock.GetUtcNow().AddMinutes(45));
        for (int i = 0; i < stores.Length; i++)
            SameState(active[i], stores[i].Read(false));
        CheckClosed(stations.ChangeShift(new ShiftCommand(Guid.NewGuid(), 1, "close", 6)));
    }

    using var restored = new StationSet(path, clock);
    var reopened = restored.Stores.ToArray();
    Check(reopened.Select(s => s.Id).SequenceEqual(ids));
    for (int i = 0; i < reopened.Length; i++)
    {
        var replay = restored.Execute(reopened[i], IssueFor(i), true);
        Check(replay.Replayed);
        SameState(active[i], replay.State);
    }
    CheckClosed(restored.ReadShift());
    clock.Advance(601);
    Check(reopened[0].Read(false).Status == "free");
    Check(reopened.Skip(1).All(s => s.Read(false).Status == "active"));
});

Run("Shift boundaries follow confirmations even when all timestamps and the visit are identical", (path, clock) =>
{
    var now = clock.GetUtcNow();
    var open = new ShiftCommand(Guid.NewGuid(), 0, "open");
    var close = new ShiftCommand(Guid.NewGuid(), 1, "close", 1);
    using (var stations = new StationSet(path, clock))
    {
        var pc = stations.Stores.Single();
        var ticket = stations.Execute(pc, Issue(pc.Read(true), 60), true).State;
        var active = stations.Execute(pc, Redeem(ticket), false).State;
        Check(stations.ReadShift() is { Revision: 0, ActiveNumber: null, LastNumber: 0, Report: null });
        Check(stations.ReadShift(0).Report is { Number: 0, Count: 1, AmountKopecks: 18000 });
        bool missing = false;
        try { stations.ReadShift(1); }
        catch (StationException error) when (error.StatusCode == 404) { missing = true; }
        Check(missing);
        RejectShift(stations, new ShiftCommand(Guid.NewGuid(), 0, "close", 0), 409);
        RejectShift(stations, open with { ExpectedCount = 0 }, 400);
        var started = stations.ChangeShift(open);
        Check(started is { Revision: 1, ActiveNumber: 1, LastNumber: 1,
            Report: { Number: 1, ClosedAtUtc: null, Count: 0, Rows.Length: 2 } });
        RejectShift(stations, new ShiftCommand(Guid.NewGuid(), 1, "open"), 409);
        RejectShift(stations, close with { ExpectedCount = null }, 400);
        var add = Extend(active, 5);
        active = stations.Execute(pc, add, true).State;
        RejectShift(stations, close with { ExpectedRevision = 0 }, 409);
        RejectShift(stations, close with { ExpectedCount = 0 }, 409);
        var closed = stations.ChangeShift(close);
        Check(closed is { Revision: 2, ActiveNumber: null, LastNumber: 1,
            Report: { Number: 1, Count: 1, Minutes: 5, AmountKopecks: 1500 } });
        Check(closed.Report!.OpenedAtUtc == now && closed.Report.ClosedAtUtc == now);
        active = stations.Execute(pc, Extend(active, 10), true).State;
        stations.ChangeShift(new ShiftCommand(Guid.NewGuid(), 2, "open"));
        Check(stations.Execute(pc, add, true).Replayed);
        stations.Execute(pc, Extend(active, 3), true);
    }
    using var restored = new StationSet(path, clock);
    foreach (var retry in new[] { open, close })
        Check(restored.ChangeShift(retry) is { Revision: 3, ActiveNumber: 2, LastNumber: 2,
            Report: { Number: 2, Count: 1, Minutes: 3, AmountKopecks: 900 } });
    // The payload would close shift 2 if the old operation ID were accepted.
    RejectShift(restored, close with { ExpectedRevision = 3 }, 409);
    Check(restored.ReadShift(1).Report is { Number: 1, Count: 1, Minutes: 5, AmountKopecks: 1500 });
    var outside = restored.ReadShift(0).Report!;
    Check(outside is { Number: 0, Count: 2, Minutes: 70, AmountKopecks: 21000, Rows.Length: 2 });
    CheckRow(outside, "07", "issue", 1, 60, 18000);
    CheckRow(outside, "07", "extend", 1, 10, 3000);
});

Run("Paired shift totals sum individually rounded prices and include unused rows", (path, clock) =>
{
    StationSet.Setup(path, clock);
    using var pair = new StationSet(path, clock);
    var seven = pair.Stores.Single(s => s.Id == "07");
    var eight = pair.Stores.Single(s => s.Id == "08");
    var opened = clock.GetUtcNow();
    pair.ChangeShift(new ShiftCommand(Guid.NewGuid(), 0, "open"));
    pair.Execute(seven, Issue(seven.Read(true), 60), true);
    var rate = seven.UpdateTariff(1, 24151);
    var issue = Issue(eight.Read(true), 30) with { TariffRevision = rate.Revision };
    var ticket = pair.Execute(eight, issue, true).State;
    var active = pair.Execute(eight, Redeem(ticket), false).State;
    for (int i = 0; i < 2; i++)
        active = pair.Execute(eight, Extend(active, 30) with { TariffRevision = rate.Revision }, true).State;
    pair.Execute(eight, End(active), true);
    Check(pair.ReadShift() is { Revision: 1, ActiveNumber: 1, Report: { Count: 4, AmountKopecks: 54228 } });
    clock.Advance(17);
    pair.ChangeShift(new ShiftCommand(Guid.NewGuid(), 1, "close", 4));
    seven.UpdateTariff(rate.Revision, 30000);
    var report = pair.ReadShift().Report!;
    Check(report.OpenedAtUtc == opened && report.ClosedAtUtc == clock.GetUtcNow());
    Check(report is { Number: 1, Rows.Length: 4, Count: 4, Minutes: 150, AmountKopecks: 54228 });
    CheckRow(report, "07", "issue", 1, 60, 18000);
    CheckRow(report, "07", "extend", 0, 0, 0);
    CheckRow(report, "08", "issue", 1, 30, 12076);
    CheckRow(report, "08", "extend", 2, 60, 24152);
    Check(pair.ReadShift(0).Report is { Count: 0, Minutes: 0, AmountKopecks: 0, Rows.Length: 4 });
});

Run("A concurrent confirmation either invalidates the closing count or falls outside the shift", (path, clock) =>
{
    using var stations = new StationSet(path, clock);
    var pc = stations.Stores.Single();
    stations.ChangeShift(new ShiftCommand(Guid.NewGuid(), 0, "open"));
    var issue = Issue(pc.Read(true), 60);
    var close = new ShiftCommand(Guid.NewGuid(), 1, "close", 0);
    var (closed, sale) = RaceWriters(() =>
    {
        try { stations.ChangeShift(close); return true; }
        catch (StationException error) when (error.StatusCode == 409) { return false; }
    }, () => stations.Execute(pc, issue, true));
    Check(!sale.Replayed && sale.State.Status == "issued");
    if (!closed)
    {
        Check(stations.ReadShift() is { Revision: 1, ActiveNumber: 1, Report.Count: 1 });
        stations.ChangeShift(new ShiftCommand(Guid.NewGuid(), 1, "close", 1));
    }
    Check(stations.ReadShift() is { Revision: 2, ActiveNumber: null, LastNumber: 1 });
    int saleReport = closed ? 0 : 1;
    CheckRow(stations.ReadShift(saleReport).Report!, "07", "issue", 1, 60, 18000);
    CheckRow(stations.ReadShift(1 - saleReport).Report!, "07", "issue", 0, 0, 0);
});

Run("Failed shift save leaves the open shift intact and the same close retryable after restart", (path, clock) =>
{
    var close = new ShiftCommand(Guid.NewGuid(), 1, "close", 1);
    using (var stations = new StationSet(path, clock))
    {
        var pc = stations.Stores.Single();
        stations.ChangeShift(new ShiftCommand(Guid.NewGuid(), 0, "open"));
        stations.Execute(pc, Issue(pc.Read(true), 120), true);
        var blocker = Directory.CreateDirectory(Path.Combine(path, "shifts.json.tmp"));
        bool failed = false;
        try { stations.ChangeShift(close); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed = true; }
        Check(failed);
        blocker.Delete();
        Check(stations.ReadShift() is { Revision: 1, ActiveNumber: 1, Report: { ClosedAtUtc: null, Count: 1 } });
    }
    using var restored = new StationSet(path, clock);
    Check(restored.ReadShift() is { Revision: 1, ActiveNumber: 1 });
    Check(restored.ChangeShift(close) is { Revision: 2, ActiveNumber: null,
        Report: { ClosedAtUtc: not null, Count: 1, Minutes: 120, AmountKopecks: 36000 } });
});

Console.WriteLine($"{scenarios} scenarios, {assertions} assertions passed.");

sealed class TestClock : TimeProvider
{
    private long ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref ticks);
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddYears(60).AddTicks(GetTimestamp());
    public void Advance(int seconds) => Interlocked.Add(ref ticks, seconds * TimeSpan.TicksPerSecond);
}
