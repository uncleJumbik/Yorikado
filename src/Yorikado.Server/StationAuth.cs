using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.RateLimiting;

namespace Yorikado.Server;

internal static class StationAuth
{
    private const string Scheme = BearerTokenDefaults.AuthenticationScheme;
    private const string Role = "station";

    public static void AddStationAccess(this IServiceCollection services, StationAccounts accounts)
    {
        // Keep the existing cookie scheme as the default. Only station endpoints
        // authenticate bearer tokens. The ephemeral protection provider is shared.
        services.AddAuthentication().AddBearerToken(Scheme, options =>
            options.BearerTokenExpiration = TimeSpan.FromMinutes(30));
        var authorization = services.AddAuthorizationBuilder();
        foreach (var id in accounts.Stations.Keys)
            authorization.AddPolicy(Policy(id), policy => policy.AddAuthenticationSchemes(Scheme)
                .RequireAuthenticatedUser().RequireRole(Role).RequireClaim(ClaimTypes.NameIdentifier, id));
        services.AddRateLimiter(options =>
        {
            foreach (var id in accounts.Stations.Keys)
                options.AddFixedWindowLimiter(Policy(id), window =>
                {
                    window.PermitLimit = 12;
                    window.Window = TimeSpan.FromMinutes(1);
                    window.QueueLimit = 0;
                });
        });
    }

    public static string Policy(string id) => "Station-" + id;

    private sealed class Credentials
    {
        public string? Secret { get; init; }
    }

    public static void MapStationLogin(this WebApplication app, string id, StationAccounts accounts)
    {
        app.MapPost($"/api/stations/{id}/connect", IResult (Credentials request) =>
        {
            if (!accounts.Matches(id, request.Secret)) return Results.Unauthorized();
            var identity = new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, id), new Claim(ClaimTypes.Role, Role)
            ], Scheme);
            return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: Scheme);
        }).RequireRateLimiting(Policy(id));
    }
}
