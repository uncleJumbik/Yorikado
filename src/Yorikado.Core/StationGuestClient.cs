using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Yorikado.Core;

// The guest protocol deliberately omits the operator's code, event log and commands.
public sealed class StationView
{
    public required string StationId { get; init; }
    public required string Status { get; init; }
    public required long Revision { get; init; }
    public Guid? SessionId { get; init; }
    public required int Minutes { get; init; }
    public DateTimeOffset? StartedAtUtc { get; init; }
    public DateTimeOffset? EndsAtUtc { get; init; }
    public required DateTimeOffset ServerNowUtc { get; init; }
    public required int RemainingSeconds { get; init; }
    public DateTimeOffset? CodeExpiresAtUtc { get; init; }

    internal bool IsValid(string expectedStation)
    {
        if (StationId != expectedStation || Revision < 0 || ServerNowUtc == default) return false;
        if (Status == "free")
            return SessionId == null && Minutes == 0 && RemainingSeconds == 0 &&
                CodeExpiresAtUtc == null && StartedAtUtc == null && EndsAtUtc == null;
        if (SessionId == null || SessionId == Guid.Empty || Minutes < 1) return false;
        if (Status == "issued")
            return CodeExpiresAtUtc > ServerNowUtc && StartedAtUtc == null && EndsAtUtc == null && RemainingSeconds == 0;
        return Status == "active" && CodeExpiresAtUtc == null && StartedAtUtc is { } start &&
            EndsAtUtc is { } end && start <= ServerNowUtc && end > ServerNowUtc &&
            (end - start).TotalMinutes == Minutes &&
            RemainingSeconds == Math.Ceiling((end - ServerNowUtc).TotalSeconds);
    }
}

/// <summary>One read/activate client per WPF window. No desk URL or arbitrary command surface.</summary>
public sealed class StationGuestClient : IDisposable
{
    private sealed class Response { public required StationView State { get; init; } }
    private sealed class Connection
    {
        public required string TokenType { get; init; }
        public required string AccessToken { get; init; }
    }
    private readonly StationOptions options;
    private readonly string route;
    private string? accessToken;
    private readonly HttpClient http;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim requests = new(1, 1);
    private long receivedAt;
    private bool connected;
    private int visitEpoch;
    public StationView? State { get; private set; }
    public string StationId => options.StationId;

    public StationGuestClient(int port, TimeProvider? clock = null, HttpMessageHandler? handler = null)
        : this(new StationOptions(port), clock, handler) { }

    public StationGuestClient(StationOptions options, TimeProvider? clock = null, HttpMessageHandler? handler = null)
    {
        this.options = options;
        route = $"/api/stations/{StationId}";
        this.clock = clock ?? TimeProvider.System;
        http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(1)
        })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{options.Port}"),
            Timeout = TimeSpan.FromSeconds(2),
            MaxResponseContentBufferSize = 16384
        };
    }

    private TimeSpan Elapsed => clock.GetElapsedTime(receivedAt);
    public bool IsFresh => connected && Elapsed < TimeSpan.FromSeconds(5);
    public bool CanRedeem => IsFresh && State is { Status: "issued", CodeExpiresAtUtc: { } limit } issued &&
        limit - issued.ServerNowUtc > Elapsed;
    public int RemainingSeconds => State is { Status: "active", EndsAtUtc: { } end } active
        ? (int)Math.Max(0, Math.Ceiling((end - active.ServerNowUtc - Elapsed).TotalSeconds)) : 0;

    public Task<bool> RefreshAsync(CancellationToken cancellationToken = default) =>
        RequestAsync(null, cancellationToken);

    /// <summary>Check a single user action against the current visit with a separate station GET.</summary>
    public Task<bool> ConfirmActiveVisitAsync(Guid visit, CancellationToken cancellationToken = default) =>
        RequestAsync(null, cancellationToken, visit);

    public Task<bool> RedeemAsync(string code, CancellationToken cancellationToken = default) =>
        code is { Length: 6 } && code.All(char.IsAsciiDigit) && CanRedeem
            ? RequestAsync(code, cancellationToken) : Task.FromResult(false);

    private async Task<bool> ConnectAsync(CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(route + "/connect",
            new { secret = options.Secret }, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK) return false;
        var result = await response.Content.ReadFromJsonAsync<Connection>(cancellationToken);
        if (result?.TokenType != "Bearer" || string.IsNullOrWhiteSpace(result.AccessToken) ||
            result.AccessToken.Any(c => c is < '!' or > '~')) return false;
        accessToken = result.AccessToken;
        return true;
    }

    private async Task<bool> RequestAsync(string? code, CancellationToken cancellationToken, Guid? confirmation = null)
    {
        var ticket = State;
        // A poll already in progress may finish first. Never carry a click across a lost
        // connection or a different visit, even if a later poll restores the same ID.
        var epoch = Volatile.Read(ref visitEpoch);
        bool CanConfirm() => !cancellationToken.IsCancellationRequested && epoch == Volatile.Read(ref visitEpoch)
            && IsFresh && State is { Status: "active" } active && active.SessionId == confirmation && RemainingSeconds > 0;
        if (confirmation != null && !CanConfirm()) return false;
        try { await requests.WaitAsync(cancellationToken); }
        catch (OperationCanceledException) when (confirmation != null) { return false; }
        try
        {
            if (confirmation != null && !CanConfirm()) return false;
            if (code != null && (!CanRedeem || State?.SessionId != ticket?.SessionId || State?.Revision != ticket?.Revision))
                return false;

            // Only a poll may reconnect. Never resubmit a code or retry a user action.
            if (options.Secret != null && accessToken == null &&
                (code != null || confirmation != null || !await ConnectAsync(cancellationToken))) return Lost();

            using var request = code == null
                ? new HttpRequestMessage(HttpMethod.Get, route)
                : new HttpRequestMessage(HttpMethod.Post, route + "/commands");
            if (accessToken != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            if (code != null)
                request.Content = JsonContent.Create(new
                {
                    operationId = Guid.NewGuid(), expectedRevision = ticket!.Revision,
                    sessionId = ticket.SessionId, action = "redeem", code
                });
            var sentAt = clock.GetTimestamp();
            using var response = await http.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                accessToken = null;
                return Lost();
            }
            bool rejected = code != null && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict;
            if (response.StatusCode != HttpStatusCode.OK && !rejected) return Lost();

            var next = code == null
                ? await response.Content.ReadFromJsonAsync<StationView>(cancellationToken)
                : (await response.Content.ReadFromJsonAsync<Response>(cancellationToken))?.State;
            if (next == null || !next.IsValid(StationId)) return Lost();
            if (code != null && !rejected && (next.Status != "active" || next.SessionId != ticket!.SessionId))
                return Lost();
            if (State?.SessionId != next.SessionId || State?.Status != next.Status)
                Interlocked.Increment(ref visitEpoch);
            // A delayed confirmation can arrive after the last fraction of a paid second.
            // Conservatively charge the entire round trip against its server-side remainder.
            receivedAt = confirmation == null ? clock.GetTimestamp() : sentAt;
            State = next;
            connected = true;
            return !rejected && (confirmation == null || CanConfirm());
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
            or IOException or NotSupportedException or InvalidOperationException or FormatException)
        {
            // HTTP errors, malformed replies and timeouts must never log payloads, codes or visit IDs.
            return Lost();
        }
        finally { requests.Release(); }
    }

    private bool Lost()
    {
        connected = false;
        Interlocked.Increment(ref visitEpoch);
        return false;
    }
    public void Dispose() => http.Dispose();
}
