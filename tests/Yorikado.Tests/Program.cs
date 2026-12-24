using System.Runtime.CompilerServices;
using Yorikado.Core;
using static Yorikado.Core.PurchaseResult;

int assertions = 0;
int scenarios = 0;
void Check(bool condition, [CallerArgumentExpression(nameof(condition))] string? expression = null)
{
    assertions++;
    if (!condition) throw new InvalidOperationException($"Assertion failed: {expression}");
}

ClubSession Guest(TimeProvider? clock = null)
{
    var session = new ClubSession(frozen: clock == null, clock: clock);
    Check(session.LoginCode("070707"));
    return session;
}

void Run(string name, Action test)
{
    test();
    scenarios++;
    Console.WriteLine($"PASS  {name}");
}

Run("Authentication and separate in-memory profiles", () =>
{
    var s = new ClubSession(frozen: true);
    Check(!s.LoginCode("070708"));
    Check(!s.LoginPhone("+7 (000) 000-00-07", "wrong"));
    Check(!s.SignedIn && !s.Expired && s.Balance == 0 && s.Seconds == 0);
    Check(!s.Register("0000000007", "demo", "Imposter"));
    Check(!s.Register("999", "demo", "Alex"));
    Check(!s.Register("0000000008", "demo", "  "));
    Check(s.LoginPhone("+7 (000) 000-00-07", "yorikado-demo"));
    Check(s.Name == "Guest" && s.Cover == "profile");
    Check(Guest().Name == "Guest");
    Check(s.Balance == 85000 && s.Seconds == 8076);
    Check(!s.LoginCode("070707"));
    s.Name = "Avery";
    s.Cover = "skyline";
    s.Favorites.Add("breach");
    s.ChangeQuantity("cola", 1);
    var request = s.CallAdmin();
    Check(s.Requests.Single() == new AdminRequest(request, "07"));
    s.Logout();
    Check(s.Name.Length == 0 && s.Requests.Count == 0 && s.Favorites.Count == 0);
    Check(s.Register("0000000008", "fiction", " Alex "));
    Check(s.SignedIn && s.Name == "Alex" && s.Cart.Count == 0 && s.Favorites.Count == 0);
    Check(s.Cover == "profile");
    s.Logout();
    Check(!s.Register("80000000008", "another", "Other"));
    Check(!s.LoginPhone("80000000008", "other"));
    Check(s.LoginPhone("+7 (000) 000-00-08", "fiction"));
    Check(s.Name == "Alex");
    s.Logout();
    Check(s.LoginCode("070707"));
    Check(s.Name == "Avery" && s.Cover == "skyline" && s.Favorites.Contains("breach"));
    Check(s.Cart.Count == 0);
});

Run("History changes only after launch and keeps six distinct recent games", () =>
{
    var s = Guest();
    Check(s.Recent.SequenceEqual(new[] { "breach", "ember", "nocturne", "velocity", "sprout", "district" }));
    s.RecordLaunch("new-game");
    s.RecordLaunch("new-game");
    s.RecordLaunch("ember");
    Check(s.History.Count == 7 && s.Recent.Count == 6);
    Check(s.Recent[0] == "ember" && s.Recent[1] == "new-game" && s.History[^1] == "district");
    s.Logout();
    Check(s.History.Count == 0);
});

Run("Order and extension use the same balance", () =>
{
    var s = Guest();
    Check(s.Order(Guid.NewGuid()) == Empty);
    Check(s.ChangeQuantity("cola", 1) && s.ChangeQuantity("burger", 1) && s.Total == 37000);
    Check(s.ChangeQuantity("cola", 1) && s.Total == 49000);
    Check(s.ChangeQuantity("cola", -1) && s.Total == 37000);
    int stock = s.Products.Single(p => p.Id == "cola").Stock;
    var id = Guid.NewGuid();
    s.FailNext = true;
    Check(s.Order(id) == Failed && s.Balance == 85000 && s.Total == 37000);
    Check(s.Transactions.Count == 0 && s.Products.Single(p => p.Id == "cola").Stock == stock);
    Check(s.Order(id) == Success && s.Balance == 48000 && s.Total == 0);
    Check(s.Products.Single(p => p.Id == "cola").Stock == stock - 1);
    Check(s.Transactions.Single().Items["burger"] == 1 && s.Transactions.Single().Amount == 37000);
    Check(s.Order(id) == Duplicate && s.Extend(id, 60) == Duplicate);
    Check(s.Extend(Guid.NewGuid(), 60) == Success && s.Balance == 30000 && s.Seconds == 11676);
    Check(s.Extend(Guid.NewGuid(), 180) == Insufficient && ClubSession.Price(180) - s.Balance == 15000);
    Check(s.Balance == 30000 && s.Seconds == 11676 && s.Transactions.Count == 2);
    s.Logout();
    Check(s.Transactions.Count == 0 && s.LoginCode("070707"));
    Check(s.Products.Single(p => p.Id == "cola").Stock == stock && s.Balance == 85000);
});

Run("Stock and budget constraints leave invalid baskets unchanged", () =>
{
    var s = Guest();
    int available = s.Products.Single(p => p.Id == "burger").Stock;
    Check(!s.ChangeQuantity("none", 1) && !s.ChangeQuantity("burger", -1));
    Check(s.ChangeQuantity("burger", available));
    Check(!s.ChangeQuantity("burger", 1) && !s.ChangeQuantity("burger", int.MaxValue));
    Check(s.Order(Guid.NewGuid()) == Insufficient && s.Cart["burger"] == available);
    Check(s.ChangeQuantity("burger", -available) && s.Cart.Count == 0);
    Check(s.ChangeQuantity("water", 2) && s.Extend(Guid.NewGuid(), 60) == Success);
    Check(s.Total == 16000);
    Check(s.Extend(Guid.NewGuid(), -60) == Unavailable && ClubSession.Price(-60) == 0);
});

Run("Tariff previews, failure and retry", () =>
{
    foreach (var (minutes, seconds, balance) in new[] { (30, 9876, 75000), (60, 11676, 67000), (180, 18876, 40000) })
    {
        var s = Guest();
        Check(s.Plans.Contains(minutes));
        Check(s.Balance - ClubSession.Price(minutes) == balance);
        var id = Guid.NewGuid();
        s.FailNext = true;
        Check(s.Extend(id, minutes) == Failed && s.Balance == 85000 && s.Seconds == 8076);
        Check(s.Extend(id, minutes) == Success && s.Balance == balance && s.Seconds == seconds);
        Check(s.Extend(id, minutes) == Duplicate && s.Transactions.Count == 1);
    }
});

Run("Elapsed time advances across pauses and stops at zero", () =>
{
    var clock = new ManualClock();
    var s = Guest(clock);
    clock.Advance(1799.99);
    Check(s.Seconds == 6277);
    Check(s.Extend(Guid.NewGuid(), 30) == Success);
    clock.Advance(0.01);
    Check(s.Seconds == 8076 && !s.Expired);
    Check(s.ChangeQuantity("cola", 1));
    clock.Advance(8076);
    Check(s.Expired && s.Seconds == 0);
    Check(s.Extend(Guid.NewGuid(), 60) == Expired && s.Order(Guid.NewGuid()) == Expired);
    clock.Advance(70);
    Check(s.Seconds == 0 && s.Balance == 75000 && s.Transactions.Count == 1);
    s.Logout();
    Check(!s.Expired && !s.SignedIn && s.Cart.Count == 0);
    var fixedTime = new ClubSession(true, clock);
    Check(fixedTime.LoginCode("070707"));
    clock.Advance(10000);
    Check(fixedTime.Seconds == 8076);
});

Run("Concurrent confirmations cannot double spend", () =>
{
    var s = Guest();
    var id = Guid.NewGuid();
    var same = Enumerable.Range(0, 40).AsParallel().Select(_ => s.Extend(id, 30)).ToArray();
    Check(same.Count(r => r == Success) == 1 && same.Count(r => r == Duplicate) == 39);
    var distinct = Enumerable.Range(0, 40).AsParallel().Select(_ => s.Extend(Guid.NewGuid(), 60)).ToArray();
    Check(distinct.Count(r => r == Success) == 4 && distinct.Count(r => r == Insufficient) == 36);
    Check(s.Balance == 3000 && s.Transactions.Count == 5 && s.Seconds == 24276);
});

if (OperatingSystem.IsWindows()) Run("Station launch list is local, exact, bounded and fails closed", () =>
{
    var dir = Directory.CreateTempSubdirectory("yorikado-list-");
    try
    {
        string config = Path.Combine(dir.FullName, "station-07.launchers.json");
        string target = Path.Combine(dir.FullName, "Inert file.exe");
        string other = Path.Combine(dir.FullName, "Other.exe");
        // Empty files exercise only lookup and validation. No Process.Start in this test.
        File.WriteAllBytes(target, []);
        string Json(string path) => System.Text.Json.JsonSerializer.Serialize(new { discord = path });
        StationLaunchList Load(string station = "07") => new(dir.FullName, station, ["discord", "steam"]);
        File.WriteAllText(Path.Combine(dir.FullName, "launchers.json"), Json(target));
        Check(Load().Status("discord") == LaunchAvailability.Unavailable);
        File.WriteAllText(config, Json(target));
        var list = Load();
        Check(!list.Invalid && list.Status("discord") == LaunchAvailability.Ready);
        Check(list.Resolve("discord") == target && list.Resolve("Discord") == null);
        Check(list.Status("steam") == LaunchAvailability.Unavailable && list.Resolve("steam") == null);
        Check(Load("08").Resolve("discord") == null);
        File.Delete(target);
        Check(list.Status("discord") == LaunchAvailability.Missing && list.Resolve("discord") == null);
        File.WriteAllBytes(target, []);
        File.WriteAllBytes(other, []);
        File.WriteAllText(config, Json(other));
        Check(list.Resolve("discord") == null && Load().Resolve("discord") == other);
        foreach (var bad in new[] { "", "null", "[]", "{", new string(' ', 65537) + "{}",
            "{\"discord\":\"\\ud800\"}", "{\"\\udc00\":\"bad\"}",
            Json(target).Replace("discord", "unknown"), Json(target).Replace("discord", "Discord"),
            Json(target).TrimEnd('}') + "," + Json(other).TrimStart('{'),
            Json(target).TrimEnd('}') + ",\"steam\":null}", "{\"discord\":{\"path\":\"file.exe\"}}",
            "{\"discord\":1}", "{\"discord\":true}", "{\"discord\":[\"test\"]}" })
        {
            File.WriteAllText(config, bad);
            var invalid = Load();
            Check(invalid.Invalid && invalid.Status("discord") == LaunchAvailability.Unavailable);
            Check(invalid.Resolve("discord") == null);
        }
        File.WriteAllBytes(config, [0x7B, 0x22, 0xFF, 0x22, 0x3A, 0x31, 0x7D]);
        Check(Load().Invalid);
        foreach (var bad in new[] { "", "app.exe", @"\app.exe", @"C:app.exe", @"C:\bad.exe --option",
            @"C:\bad.exe:other.exe", @"C:\Apps\..\app.exe", @"C:\.\app.exe", @"C:\Apps.\a.exe",
            @"C:\Apps \a.exe", @"\\host\share\a.exe", @"\\?\C:\a.exe", "https://example.invalid/a.exe",
            @"C:\%TEMP%\a.exe", @"C:\file.cmd", @"C:\app.lnk", @"C:\a.exe ", @"C:\a?.exe", "C:\\a\0.exe",
            "\"C:\\a.exe\" \"C:\\b.exe", "C:/app.exe", @"C:\.exe" })
        {
            File.WriteAllText(config, Json(bad));
            var invalid = Load();
            Check(invalid.Invalid && invalid.Resolve("discord") == null);
        }
        File.Delete(config);
        Check(list.Resolve("discord") == null);
    }
    finally
    {
        foreach (var name in new[] { "station-07.launchers.json", "launchers.json", "Inert file.exe", "Other.exe" })
            File.Delete(Path.Combine(dir.FullName, name));
        dir.Delete();
    }
});

Console.WriteLine($"{scenarios} scenarios, {assertions} assertions passed.");

await Yorikado.Tests.StationGuestTests.RunAsync();

sealed class ManualClock : TimeProvider
{
    private long _timestamp;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _timestamp;
    public void Advance(double seconds) => _timestamp += (long)Math.Round(seconds * TimestampFrequency);
}
