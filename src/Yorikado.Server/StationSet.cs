namespace Yorikado.Server;

public sealed class StationSet : IDisposable
{
    private readonly List<StationStore> stores = [];
    private readonly object issuing = new();
    private readonly ShiftBook shifts;

    internal int ShiftRevision => shifts.Revision;
    public ShiftView ReadShift(int? number = null) => shifts.Access(number);
    public ShiftView ChangeShift(ShiftCommand command) => shifts.Access(command: command);

    internal StationAccounts? Accounts { get; }
    internal TariffBook Pricing => stores[0].Pricing;
    // Paired means each station must present its own profile, including larger rosters.
    public bool Paired => Accounts != null;
    public IEnumerable<StationStore> Stores => stores.AsReadOnly();

    public StationSet(string directory, TimeProvider clock)
    {
        try
        {
            stores.Add(new StationStore(directory, clock));
            Accounts = StationAccounts.Load(directory);
            if (Accounts != null)
                foreach (string id in StationRoster.FromData(Accounts.Stations.Keys).Skip(1))
                    stores.Add(new StationStore(directory, clock, id, Pricing));
            shifts = new ShiftBook(directory, clock, stores);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static void Setup(string directory, TimeProvider clock, params string[] stationIds)
    {
        var ids = StationRoster.Normalize(stationIds.Length == 0 ? StationRoster.DefaultPair : stationIds);
        var opened = new List<StationStore>();
        try
        {
            opened.Add(new StationStore(directory, clock));
            if (StationAccounts.Load(directory) != null)
                throw new InvalidDataException("Stations already configured.");
            foreach (string id in ids.Skip(1))
                opened.Add(new StationStore(directory, clock, id, opened[0].Pricing));
            foreach (var store in opened) store.EnsurePersisted();
            StationAccounts.Create(directory, ids);
        }
        finally
        {
            foreach (var store in opened.AsEnumerable().Reverse()) store.Dispose();
        }
    }

    public Reply Execute(StationStore store, Command command, bool desk)
    {
        if (!stores.Contains(store)) throw new ArgumentException("Unknown station.", nameof(store));
        if (!Paired || !desk || command.Action != "issue") return store.Execute(command, desk);

        // Only issuance needs coordination. Inspect live reservations without expiring neighbouring visits.
        lock (issuing)
        {
            var reserved = stores.Where(s => s != store).Select(s => s.ReservedCode)
                .OfType<string>().ToHashSet(StringComparer.Ordinal);
            return store.ExecuteReserved(command, true, reserved);
        }
    }

    public void Dispose()
    {
        foreach (var store in stores.AsEnumerable().Reverse()) store.Dispose();
    }
}
