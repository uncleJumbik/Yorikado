using System.Net;
using System.Text;
using System.Text.Json;
using Yorikado.Core;

namespace Yorikado.Tests;

public static class StationGuestTests
{
    private const int Port = 54321;
    private const string TestCode = "654321";
    private const long IssuedRevision = 17;
    private static readonly Guid Session = Guid.Parse("ed8a38ed-3043-4f20-9cfc-c4bbe34965e5");

    public static async Task RunAsync()
    {
        int checks = 0;
        string phase = "initial state";
        void Check(bool ok)
        {
            if (!ok) throw new InvalidOperationException();
            checks++;
        }

        try
        {
            var clock = new TestClock();
            var server = new FakeStation();
            using var client = new StationGuestClient(Port, clock, server);
            var visit = new ClubSession();
            Check(!visit.OpenStationGuest(client, "Guest"));
            var now = clock.GetUtcNow();
            // The guest endpoint sends the complete public snapshot, without the desk's values.
            var issued = new
            {
                StationId = "07", Revision = IssuedRevision, Status = "issued", SessionId = (Guid?)Session,
                Code = (string?)null, Minutes = 10, StartedAtUtc = (DateTimeOffset?)null,
                EndsAtUtc = (DateTimeOffset?)null, ServerNowUtc = now, RemainingSeconds = 0,
                CodeExpiresAtUtc = (DateTimeOffset?)now.AddMinutes(5), Events = Array.Empty<object>(),
                StationOnline = (bool?)null
            };
            var free = issued with
            {
                Revision = IssuedRevision - 1, Status = "free", SessionId = null, Minutes = 0, CodeExpiresAtUtc = null
            };

            Check(!client.IsFresh && !client.CanRedeem && client.State == null);
            Check(!await client.RedeemAsync(TestCode) && server.Posts == 0);
            server.Get = () => Json(free);
            Check(await client.RefreshAsync() && client.IsFresh && !client.CanRedeem);
            Check(!await client.RedeemAsync(TestCode) && server.Posts == 0);

            phase = "issued ticket and input validation";
            server.Get = () => Json(issued);
            Check(await client.RefreshAsync() && client.IsFresh && client.CanRedeem);
            Check(client.State is { StationId: "07", Status: "issued", Revision: IssuedRevision } ticket
                && ticket.SessionId == Session && ticket.CodeExpiresAtUtc == issued.CodeExpiresAtUtc);
            foreach (string invalid in new[] { "", "12345", "1234567", "12a456" })
                Check(!await client.RedeemAsync(invalid) && server.Posts == 0);

            phase = "stale ticket";
            clock.Advance(6);
            Check(!client.IsFresh && !client.CanRedeem);
            Check(!await client.RedeemAsync(TestCode) && server.Posts == 0);

            phase = "unsuccessful refresh";
            now = clock.GetUtcNow();
            var fresh = issued with { ServerNowUtc = now };
            Func<HttpResponseMessage>[] failures =
            [
                () => Json(fresh with { StationId = "08" }),
                () => Body(""),
                () => Body("{"),
                () => Body("null"),
                () => Body("{}"),
                () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                Offline
            ];
            foreach (var failure in failures)
            {
                server.Get = () => Json(fresh);
                Check(await client.RefreshAsync() && client.IsFresh && client.CanRedeem);
                server.Get = failure;
                Check(!await client.RefreshAsync() && !client.IsFresh && !client.CanRedeem);
                Check(!await client.RedeemAsync(TestCode) && server.Posts == 0);
            }
            Check(client.State is { StationId: "07", Status: "issued", Revision: IssuedRevision });

            phase = "redeem and monotonic countdown";
            server.Get = () => Json(fresh);
            Check(await client.RefreshAsync());
            var active = fresh with
            {
                Revision = IssuedRevision + 1, Status = "active", StartedAtUtc = now,
                EndsAtUtc = now.AddMinutes(10), RemainingSeconds = 600, CodeExpiresAtUtc = null
            };
            server.Post = () => Json(new { State = active, Replayed = false });
            Check(await client.RedeemAsync(TestCode) && server.Posts == 1 && server.RequestsValid);
            Check(client.State is { Status: "active" } started && started.SessionId == Session);
            Check(client.IsFresh && !client.CanRedeem && client.RemainingSeconds == 600);
            Check(visit.OpenStationGuest(client, "Guest"));
            Check(visit.SignedIn && visit.Seconds == 600 && visit.Balance == 0 && visit.Products.Count == 0);
            Check(visit.Extend(Guid.NewGuid(), 30) == PurchaseResult.Unavailable);
            Check(!visit.ChangeQuantity("cola", 1) && visit.Order(Guid.NewGuid()) == PurchaseResult.Unavailable);
            Check(!await client.RedeemAsync(TestCode) && server.Posts == 1);
            clock.Advance(3);
            clock.Wall = clock.Wall.AddHours(2);
            Check(client.RemainingSeconds == 597);
            clock.Wall = now.AddSeconds(3);

            phase = "extension, disconnected station and end";
            var extended = active with
            {
                Revision = active.Revision + 1, Minutes = 40, EndsAtUtc = now.AddMinutes(40),
                ServerNowUtc = now.AddSeconds(3), RemainingSeconds = 2397
            };
            server.Get = () => Json(extended);
            Check(await client.RefreshAsync() && client.RemainingSeconds == 2397);
            Check(client.State?.EndsAtUtc == extended.EndsAtUtc && visit.Seconds == 2397);
            server.Get = Offline;
            Check(!await client.RefreshAsync() && !client.IsFresh);
            Check(client.State?.Revision == extended.Revision && client.State?.SessionId == Session);
            var ended = free with { Revision = extended.Revision + 1, ServerNowUtc = extended.ServerNowUtc };
            server.Get = () => Json(ended);
            Check(await client.RefreshAsync() && client.IsFresh && !client.CanRedeem);
            Check(client.State is { Status: "free", SessionId: null } && client.RemainingSeconds == 0);
            Check(server.Posts == 1 && server.RequestsValid);

            Check(visit.Expired);
            visit.Logout();
            Check(!visit.SignedIn);

            phase = "an explicit action requires a separate GET for the displayed visit";
            var timer = new TestClock();
            var desk = new FakeStation { Get = () => Json(active) };
            using var guestAction = new StationGuestClient(Port, timer, desk);
            Check(!await guestAction.ConfirmActiveVisitAsync(Session) && desk.Reads == 0);
            Check(await guestAction.RefreshAsync());
            Check(!await guestAction.ConfirmActiveVisitAsync(Guid.NewGuid()) && desk.Reads == 1);
            desk.Get = () => Json(extended);
            Check(await guestAction.ConfirmActiveVisitAsync(Session) && guestAction.RemainingSeconds == 2397);
            Check(desk is { Reads: 2, Posts: 0, Connections: 0, RequestsValid: true });

            phase = "visit ended or replaced before the next poll";
            desk.Get = () => Json(ended);
            Check(!await guestAction.ConfirmActiveVisitAsync(Session) && guestAction.State?.Status == "free");
            Check(!await guestAction.ConfirmActiveVisitAsync(Session) && desk.Reads == 3);
            desk.Get = () => Json(active);
            Check(await guestAction.RefreshAsync());
            var replacement = extended with { SessionId = Guid.NewGuid() };
            desk.Get = () => Json(replacement);
            Check(!await guestAction.ConfirmActiveVisitAsync(Session) && guestAction.State?.SessionId == replacement.SessionId);
            Check(!await guestAction.ConfirmActiveVisitAsync(Session) && desk.Reads == 5);

            phase = "stale or expired before the click and expired during the GET";
            desk.Get = () => Json(active);
            Check(await guestAction.RefreshAsync());
            timer.Advance(5);
            Check(!await guestAction.ConfirmActiveVisitAsync(Session) && desk.Reads == 6);
            var lastSecond = active with { ServerNowUtc = now.AddSeconds(599), RemainingSeconds = 1 };
            desk.Get = () => Json(lastSecond);
            Check(await guestAction.RefreshAsync() && guestAction.RemainingSeconds == 1);
            timer.Advance(1);
            Check(guestAction.IsFresh && !await guestAction.ConfirmActiveVisitAsync(Session) && desk.Reads == 7);
            Check(await guestAction.RefreshAsync());
            desk.Get = () => { timer.Advance(1); return Json(lastSecond); };
            Check(!await guestAction.ConfirmActiveVisitAsync(Session) && guestAction.RemainingSeconds == 0);

            phase = "offline before the freshness timeout, no action queued during recovery";
            desk.Get = () => Json(active);
            Check(await guestAction.RefreshAsync() && guestAction.IsFresh);
            desk.Get = Offline;
            Check(!await guestAction.ConfirmActiveVisitAsync(Session) && !guestAction.IsFresh);
            var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            desk.PendingGet = token => pending.Task.WaitAsync(token);
            var recovering = guestAction.RefreshAsync();
            var blocked = guestAction.ConfirmActiveVisitAsync(Session);
            Check(!recovering.IsCompleted && blocked.IsCompletedSuccessfully && !blocked.Result);
            int reads = desk.Reads;
            desk.PendingGet = null;
            desk.Get = () => Json(active);
            pending.SetResult(Json(active));
            Check(await recovering && desk.Reads == reads);
            Check(await guestAction.ConfirmActiveVisitAsync(Session) && desk.Reads == reads + 1);

            phase = "an in-flight poll cannot substitute for or outlive an action check";
            foreach (var reply in new[] { active, ended })
            {
                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                desk.PendingGet = token => pending.Task.WaitAsync(token);
                var poll = guestAction.RefreshAsync();
                reads = desk.Reads;
                var confirm = guestAction.ConfirmActiveVisitAsync(Session);
                Check(!confirm.IsCompleted && desk.Reads == reads);
                using var stop = new CancellationTokenSource();
                var cancelled = guestAction.ConfirmActiveVisitAsync(Session, stop.Token);
                stop.Cancel();
                Check(!await cancelled && desk.Reads == reads);
                desk.PendingGet = null;
                pending.SetResult(Json(reply));
                Check(await poll);
                bool stillActive = reply.Status == "active";
                Check(await confirm == stillActive && desk.Reads == reads + (stillActive ? 1 : 0));
            }
            phase = "cancelling a confirmation in flight";
            Check(await guestAction.RefreshAsync());
            pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            desk.PendingGet = token => pending.Task.WaitAsync(token);
            using (var stop = new CancellationTokenSource())
            {
                var confirm = guestAction.ConfirmActiveVisitAsync(Session, stop.Token);
                Check(!confirm.IsCompleted);
                stop.Cancel();
                Check(!await confirm);
            }
            Check(desk is { Posts: 0, Connections: 0, RequestsValid: true });

            phase = "ticket expires between reads";
            server.Get = () => Json(fresh with { CodeExpiresAtUtc = fresh.ServerNowUtc.AddSeconds(1) });
            Check(await client.RefreshAsync() && client.CanRedeem);
            clock.Advance(2);
            Check(client.IsFresh && !client.CanRedeem && !await client.RedeemAsync(TestCode) && server.Posts == 1);

            phase = "no automatic retry after rejected or lost POST";
            Func<HttpResponseMessage>[] postFailures =
            [
                () => Body("{\"error\":\"invalid_code\"}", HttpStatusCode.BadRequest),
                Offline
            ];
            foreach (var failure in postFailures)
            {
                var endpoint = new FakeStation { Get = () => Json(fresh), Post = failure };
                using var guest = new StationGuestClient(Port, clock, endpoint);
                Check(await guest.RefreshAsync() && guest.CanRedeem);
                Check(!await guest.RedeemAsync(TestCode) && endpoint.Posts == 1);
                Check(await guest.RefreshAsync() && endpoint.Posts == 1 && endpoint.RequestsValid);
            }

            phase = "station selection and profile validation";
            Check(StationOptions.TryParse(["--windowed"], out var normal) && normal == null);
            Check(StationOptions.TryParse(["--station", "07"], out var legacy) &&
                legacy is { StationId: "07", Port: 5077 });
            Check(StationOptions.TryParse(["--STATION", "07", "--port", "1"], out var custom) &&
                custom is { StationId: "07", Port: 1 });
            foreach (string[] bad in new string[][]
            {
                ["--station"], ["--station", "7"], ["--station", "08"], ["--station", "09"],
                ["--station", "07", "--station", "07"], ["--station", "07", "--port", "0"],
                ["--station", "07", "--port", "65536"], ["--station", "07", "--port", "1", "--port", "1"],
                ["--station", "07", "--station-profile"], ["--station", "07", "--station-profile", "local.json"],
                ["--station", "07", "--station-profile=missing"], ["--port", "5077"]
            }) Check(!StationOptions.TryParse(bad, out var invalid) && invalid == null);
            foreach (string isolated in new[] { "--demo", "--visual-test", "--smoke-test" })
                Check(StationOptions.TryParse(["--station", "08", "--station-profile", "missing", isolated], out var offline)
                    && offline == null);

            foreach (string id in new[] { "", "0", "00", "007", "9", "０９", "/1", " 7", "+7", "AA", ".." })
                Check(!StationOptions.IsValidId(id));
            foreach (string id in new[] { "01", "07", "08", "09", "10", "11", "99" })
            {
                string secret = new(id == "07" ? 'A' : 'B', 64);
                var options = LoadTestProfile(id, secret, Check);
                phase = "profiled station connection";
                var stationIssued = fresh with { StationId = id };
                var stationActive = active with { StationId = id };
                var otherStation = stationActive with { StationId = id == "07" ? "08" : "07" };
                var remote = new FakeStation(id)
                {
                    ExpectedSecret = secret,
                    Get = () => Json(stationIssued),
                    Connect = () => new HttpResponseMessage(HttpStatusCode.Unauthorized)
                };
                using var profiled = new StationGuestClient(options, clock, remote);
                Check(profiled.StationId == id);
                Check(!await profiled.RefreshAsync() && !profiled.IsFresh && remote.Reads == 0);
                remote.Connect = () => Json(new { accessToken = "unused", tokenType = "Other" });
                Check(!await profiled.RefreshAsync() && remote.Reads == 0 && remote.RequestsValid);
                remote.ExpectedToken = "first";
                remote.Connect = () => Json(new
                {
                    tokenType = "Bearer", accessToken = remote.ExpectedToken, expiresIn = 3600, refreshToken = "unused"
                });
                Check(await profiled.RefreshAsync() && profiled.CanRedeem && remote.RequestsValid);
                Check(await profiled.RefreshAsync() && remote is { Connections: 3, Reads: 2 });

                phase = "expired bearer on redeem, no automatic code retry";
                remote.Post = () => new HttpResponseMessage(HttpStatusCode.Unauthorized);
                Check(!await profiled.RedeemAsync(TestCode) && !profiled.IsFresh && !profiled.CanRedeem);
                Check(!await profiled.RedeemAsync(TestCode) && remote is { Posts: 1, Connections: 3 });
                remote.ExpectedToken = "second";
                Check(await profiled.RefreshAsync() && profiled.CanRedeem && remote is
                    { Posts: 1, Reads: 3, Connections: 4, RequestsValid: true });

                phase = "wrong station in command reply";
                remote.Post = () => Json(new { state = otherStation });
                Check(!await profiled.RedeemAsync(TestCode) && !profiled.IsFresh);
                Check(profiled.State?.StationId == id && profiled.State.Status == "issued");
                Check(await profiled.RefreshAsync() && profiled.CanRedeem && remote.Posts == 2);
                remote.Post = () => Json(new { state = stationActive });
                Check(await profiled.RedeemAsync(TestCode) && profiled.RemainingSeconds == 600);

                phase = "wrong station on poll and reconnect after server restart";
                remote.Get = () => Json(otherStation with { Revision = 100 });
                Check(!await profiled.RefreshAsync() && !profiled.IsFresh && profiled.State?.StationId == id);
                Check(profiled.State?.Revision == stationActive.Revision);
                remote.Get = () => Json(stationActive);
                Check(await profiled.RefreshAsync() && profiled.IsFresh);
                remote.Get = () => new HttpResponseMessage(HttpStatusCode.Unauthorized);
                Check(!await profiled.RefreshAsync() && !profiled.IsFresh && remote.Connections == 4);
                remote.ExpectedToken = "third";
                remote.Get = () => Json(stationActive);
                Check(await profiled.RefreshAsync() && profiled.IsFresh && remote is
                    { Connections: 5, Posts: 3, RequestsValid: true });

                phase = "only a poll can reconnect after action confirmation loses authorization";
                remote.Get = () => new HttpResponseMessage(HttpStatusCode.Unauthorized);
                Check(!await profiled.ConfirmActiveVisitAsync(Session) && !profiled.IsFresh && remote.Connections == 5);
                remote.ExpectedToken = "fourth";
                remote.Get = () => Json(stationActive);
                int beforeRecovery = remote.Reads;
                Check(!await profiled.ConfirmActiveVisitAsync(Session) && remote.Reads == beforeRecovery && remote.Connections == 5);
                Check(await profiled.RefreshAsync() && remote.Reads == beforeRecovery + 1 && remote.Connections == 6);
                Check(await profiled.ConfirmActiveVisitAsync(Session) && remote.Reads == beforeRecovery + 2);
                Check(remote is { Connections: 6, Posts: 3, RequestsValid: true });
            }
        }
        catch (Exception)
        {
            // An exception from the client could contain the submitted code or a response body.
            throw new InvalidOperationException($"Guest station test failed in {phase}, check {checks + 1}.");
        }
        Console.WriteLine($"PASS  Guest station client, {checks} checks");
    }

    private static HttpResponseMessage Offline() => throw new HttpRequestException("Offline");
    private static HttpResponseMessage Json(object value) => Body(JsonSerializer.Serialize(value, JsonSerializerOptions.Web));
    private static HttpResponseMessage Body(string value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(value, Encoding.UTF8, "application/json") };

    private static StationOptions LoadTestProfile(string id, string secret, Action<bool> check)
    {
        var directory = Directory.CreateTempSubdirectory("yorikado profile ");
        var path = Path.Combine(directory.FullName, "station.json");
        string[] args = ["--port", Port.ToString(), "--windowed", "--station-profile", path, "--station", id];
        try
        {
            check(!StationOptions.TryParse(args, out _));
            foreach (var invalid in new[] { "{", "null", "[]", "{}", "{\"secret\":1}",
                JsonSerializer.Serialize(new { stationId = id == "09" ? "08" : "09", secret }),
                JsonSerializer.Serialize(new { stationId = id, secret = secret.ToLowerInvariant() }),
                JsonSerializer.Serialize(new { stationId = id, secret = secret[..63] }),
                JsonSerializer.Serialize(new { stationId = id, secret = secret + "0" }),
                JsonSerializer.Serialize(new { stationId = id, secret = new string('G', 64) }) })
            {
                File.WriteAllText(path, invalid);
                check(!StationOptions.TryParse(args, out var bad) && bad == null);
            }
            File.WriteAllText(path, JsonSerializer.Serialize(new { stationId = id, secret }));
            check(!StationOptions.TryParse(["--station-profile", path], out _));
            check(!StationOptions.TryParse(["--station", id == "07" ? "08" : "07", "--station-profile", path], out _));
            check(!StationOptions.TryParse([.. args, "--station-profile", path], out _));
            check(StationOptions.TryParse(args, out var result) && result?.StationId == id && result.Port == Port);
            return result!;
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    private sealed class FakeStation(string stationId = "07") : HttpMessageHandler
    {
        public Func<HttpResponseMessage> Get { get; set; } = Offline;
        public Func<CancellationToken, Task<HttpResponseMessage>>? PendingGet { get; set; }
        public Func<HttpResponseMessage> Post { get; set; } = Offline;
        public Func<HttpResponseMessage> Connect { get; set; } = Offline;
        public string? ExpectedSecret { get; init; }
        public string? ExpectedToken { get; set; }
        public int Connections { get; private set; }
        public int Reads { get; private set; }
        public int Posts { get; private set; }
        public bool RequestsValid { get; private set; } = true;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = $"http://127.0.0.1:{Port}/api/stations/{stationId}";
            if (request.RequestUri?.AbsoluteUri == url + "/connect")
            {
                Connections++;
                using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                RequestsValid &= request.Method == HttpMethod.Post && request.Headers.Authorization == null &&
                    request.Content.Headers.ContentType?.MediaType == "application/json" &&
                    payload.RootElement.EnumerateObject().Count() == 1 &&
                    payload.RootElement.GetProperty("secret").GetString() == ExpectedSecret;
                return Connect();
            }
            RequestsValid &= request.Headers.Authorization?.ToString() == (ExpectedToken == null ? null : "Bearer " + ExpectedToken);
            if (request.Method == HttpMethod.Get)
            {
                Reads++;
                RequestsValid &= request.RequestUri?.AbsoluteUri == url;
                return PendingGet == null ? Get() : await PendingGet(token);
            }
            Posts++;
            RequestsValid &= request.Method == HttpMethod.Post && request.RequestUri?.AbsoluteUri == url + "/commands";
            bool valid = false;
            try
            {
                using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var body = doc.RootElement;
                valid = body.EnumerateObject().Count() == 5 && body.GetProperty("action").GetString() == "redeem"
                    && body.GetProperty("expectedRevision").GetInt64() == IssuedRevision
                    && body.GetProperty("sessionId").GetGuid() == Session
                    && body.GetProperty("operationId").GetGuid() != Guid.Empty
                    && body.GetProperty("code").GetString() == TestCode;
            }
            finally { RequestsValid &= valid; }
            return Post();
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private long ticks = TimeSpan.TicksPerDay;
        public DateTimeOffset Wall { get; set; } = new(2030, 3, 14, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Wall;
        public override long GetTimestamp() => ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(int seconds)
        {
            ticks += seconds * TimeSpan.TicksPerSecond;
            Wall = Wall.AddSeconds(seconds);
        }
    }
}
