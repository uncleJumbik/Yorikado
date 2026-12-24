using System.Collections.Immutable;

namespace Yorikado.Core;

public enum PurchaseResult { Success, Duplicate, Insufficient, Failed, Expired, Empty, Unavailable }

public sealed record Receipt(Guid Id, int Amount, int Minutes, IReadOnlyDictionary<string, int> Items);
public sealed record AdminRequest(string Id, string Station);

public interface ICheckout
{
    IReadOnlyList<Product> Products { get; }
    IReadOnlyDictionary<string, int> Cart { get; }
    int Total { get; }
    bool ChangeQuantity(string productId, int delta);
    PurchaseResult Order(Guid id);
    PurchaseResult Extend(Guid id, int minutes);
}

public interface IAdminCalls
{
    string CallAdmin();
}

/// <summary>
/// One workstation. A profile survives logout, a visit does not. Checkout operations
/// publish one immutable visit, so a failed purchase cannot partially debit the guest.
/// </summary>
public sealed class ClubSession(bool frozen = false, TimeProvider? clock = null, IAccounts? accounts = null)
    : ICheckout, IAdminCalls
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly IAccounts _accounts = accounts ?? new LocalAccounts();
    private readonly Lock _gate = new();
    private volatile Visit? _visit;
    private ImmutableList<AdminRequest> _requests = [];

    private sealed record Visit(PlayerProfile Profile, long Start)
    {
        public StationGuestClient? Station { get; init; }
        public int Duration { get; init; } = DemoData.Seconds;
        public int Balance { get; init; } = DemoData.Balance;
        public ImmutableArray<Product> Stock { get; init; } = DemoData.Products;
        public ImmutableDictionary<string, int> Cart { get; init; } = ImmutableDictionary<string, int>.Empty;
        public ImmutableList<Receipt> Receipts { get; init; } = [];

        public int Total => Stock.Sum(p => p.Price * Cart.GetValueOrDefault(p.Id));
    }

    public bool SignedIn => _visit is not null;
    public Guid ProfileId => _visit?.Profile.Id ?? Guid.Empty;
    public bool Expired => _visit is { } visit && Remaining(visit) == 0;
    public int Seconds => _visit is { } visit ? Remaining(visit) : 0;
    public int Balance => _visit?.Balance ?? 0;
    public string Name
    {
        get => _visit?.Profile.Name ?? "";
        set
        {
            if (_visit is { } visit && !string.IsNullOrWhiteSpace(value)) visit.Profile.Name = value.Trim();
        }
    }
    public string Cover
    {
        get => _visit?.Profile.Cover ?? "profile";
        set
        {
            if (_visit is { } visit && !string.IsNullOrWhiteSpace(value)) visit.Profile.Cover = value;
        }
    }

    public HashSet<string> Favorites => _visit?.Profile.Favorites ?? [];
    public IReadOnlyList<string> History => _visit?.Profile.History ?? [];
    public IReadOnlyList<string> Recent => History.Take(6).ToArray();
    public IReadOnlyDictionary<string, int> Cart => _visit?.Cart ?? ImmutableDictionary<string, int>.Empty;
    public IReadOnlyList<Product> Products => _visit?.Stock ?? DemoData.Products;
    public IReadOnlyList<int> Plans { get; } = DemoData.Tariffs.Select(t => t.Minutes).ToImmutableArray();
    public int Total => _visit?.Total ?? 0;
    public IReadOnlyList<Receipt> Transactions => _visit?.Receipts ?? [];
    public IReadOnlyList<AdminRequest> Requests => _requests;
    public bool FailNext { get; set; }

    public static int Price(int minutes) => DemoData.Tariffs.FirstOrDefault(t => t.Minutes == minutes)?.Price ?? 0;

    private int Remaining(Visit visit)
    {
        if (visit.Station != null) return visit.Station.RemainingSeconds;
        if (frozen) return visit.Duration;
        long elapsed = _clock.GetElapsedTime(visit.Start).Ticks / TimeSpan.TicksPerSecond;
        return (int)Math.Max(0L, visit.Duration - elapsed);
    }

    // A connected guest gets a fresh in-memory browsing profile and no local wallet or stock.
    public bool OpenStationGuest(StationGuestClient station, string name)
    {
        lock (_gate)
        {
            if (SignedIn || !station.IsFresh || station.RemainingSeconds <= 0) return false;
            _visit = new Visit(new PlayerProfile(name), _clock.GetTimestamp())
                { Station = station, Balance = 0, Stock = [] };
            return true;
        }
    }

    public bool LoginCode(string code) => Begin(() => _accounts.ByCode(code));
    public bool LoginPhone(string phone, string password) => Begin(() => _accounts.ByPhone(phone, password));
    public bool Register(string phone, string password, string name) =>
        Begin(() => _accounts.Create(phone, password, name));

    private bool Begin(Func<PlayerProfile?> authenticate)
    {
        lock (_gate)
        {
            if (SignedIn || authenticate() is not { } profile) return false;
            _visit = new Visit(profile, _clock.GetTimestamp());
            return true;
        }
    }

    public void Logout()
    {
        lock (_gate)
        {
            _visit = null;
            _requests = [];
            FailNext = false;
        }
    }

    public void RecordLaunch(string id)
    {
        lock (_gate)
        {
            if (_visit is not { } visit || Remaining(visit) == 0 || string.IsNullOrWhiteSpace(id)) return;
            var profile = visit.Profile;
            profile.History = profile.History.Remove(id).Insert(0, id);
        }
    }

    public string CallAdmin()
    {
        lock (_gate)
        {
            var request = new AdminRequest(Guid.NewGuid().ToString("N"), DemoData.Station);
            _requests = _requests.Add(request);
            return request.Id;
        }
    }

    public bool ChangeQuantity(string productId, int delta)
    {
        lock (_gate)
        {
            if (_visit is not { } visit || Remaining(visit) == 0 || delta == 0) return false;
            var product = visit.Stock.FirstOrDefault(p => p.Id == productId);
            long count = (long)visit.Cart.GetValueOrDefault(productId) + delta;
            if (product is null || count < 0 || count > product.Stock) return false;
            var cart = count == 0 ? visit.Cart.Remove(productId) : visit.Cart.SetItem(productId, (int)count);
            _visit = visit with { Cart = cart };
            return true;
        }
    }

    public PurchaseResult Order(Guid id) => Purchase(id, null);
    public PurchaseResult Extend(Guid id, int minutes) => Purchase(id, minutes);

    private PurchaseResult Purchase(Guid id, int? minutes)
    {
        lock (_gate)
        {
            if (_visit is not { } visit || Remaining(visit) == 0) return PurchaseResult.Expired;
            if (visit.Station != null) return PurchaseResult.Unavailable;
            if (id == Guid.Empty) return PurchaseResult.Failed;
            if (visit.Receipts.Any(r => r.Id == id)) return PurchaseResult.Duplicate;

            bool order = minutes is null;
            if (order && visit.Cart.IsEmpty) return PurchaseResult.Empty;
            if (order && visit.Stock.Any(p => visit.Cart.GetValueOrDefault(p.Id) > p.Stock))
                return PurchaseResult.Unavailable;

            int amount = minutes is int duration ? Price(duration) : visit.Total;
            if (amount <= 0) return PurchaseResult.Unavailable;
            if (visit.Balance < amount) return PurchaseResult.Insufficient;
            if (FailNext)
            {
                FailNext = false;
                return PurchaseResult.Failed;
            }

            var items = order ? visit.Cart : ImmutableDictionary<string, int>.Empty;
            var receipt = new Receipt(id, amount, minutes ?? 0, items);
            _visit = visit with
            {
                Balance = visit.Balance - amount,
                Duration = visit.Duration + receipt.Minutes * 60,
                Receipts = visit.Receipts.Add(receipt),
                Cart = order ? visit.Cart.Clear() : visit.Cart,
                Stock = order
                    ? visit.Stock.Select(p => p with { Stock = p.Stock - items.GetValueOrDefault(p.Id) }).ToImmutableArray()
                    : visit.Stock
            };
            return PurchaseResult.Success;
        }
    }
}
