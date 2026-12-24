using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;

namespace Yorikado.Server;

internal static class OperatorAuth
{
    public const string Desk = "Desk";
    public const string Role = "operator";
    private const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;

    public static void AddOperatorAccess(this IServiceCollection services, OperatorAccount account)
    {
        services.AddSingleton(account);
        // No machine key ring. A process restart invalidates all operator and CSRF cookies.
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddMemoryCache();
        services.AddSingleton<ITicketStore, OperatorTickets>();
        services.AddAuthentication(Scheme).AddCookie(options =>
        {
            options.Cookie.Name = "Yorikado.Operator";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.LoginPath = "/login";
            options.Events.OnRedirectToLogin = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api"))
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                else context.Response.Redirect("/login");
                return Task.CompletedTask;
            };
        });
        services.AddOptions<CookieAuthenticationOptions>(Scheme)
            .Configure<ITicketStore>((options, tickets) => options.SessionStore = tickets);
        services.AddAuthorizationBuilder().AddPolicy(Desk, policy =>
            policy.RequireAuthenticatedUser().RequireRole(Role));
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "Yorikado.Csrf";
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.HttpOnly = true;
        });
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddFixedWindowLimiter("login", window =>
            {
                window.PermitLimit = 8;
                window.Window = TimeSpan.FromMinutes(1);
                window.QueueLimit = 0;
            });
        });
    }

    private sealed class LoginRequest
    {
        public string? Password { get; init; }
    }

    public static void MapOperatorAccess(this WebApplication app)
    {
        app.MapGet("/api/auth/token", (HttpContext context, IAntiforgery csrf) =>
            Results.Ok(new { token = csrf.GetAndStoreTokens(context).RequestToken }));

        app.MapPost("/api/auth/login", async Task<IResult> (HttpContext context,
            LoginRequest login, OperatorAccount account) =>
        {
            if (!account.Matches(login.Password)) return Results.Unauthorized();
            var identity = new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, Role),
                new Claim(ClaimTypes.Role, Role)
            ], Scheme);
            await context.SignInAsync(Scheme, new ClaimsPrincipal(identity));
            return Results.NoContent();
        }).RequireRateLimiting("login").RequireCsrf();

        app.MapPost("/api/auth/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(Scheme);
            return Results.NoContent();
        }).RequireAuthorization(Desk).RequireCsrf();
    }

    public static RouteHandlerBuilder RequireCsrf(this RouteHandlerBuilder route) =>
        route.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            var csrf = context.RequestServices.GetRequiredService<IAntiforgery>();
            if (!await csrf.IsRequestValidAsync(context)) return Results.StatusCode(403);
            return await next(invocation);
        });
}

// Removing the ticket on sign-out also invalidates a previously copied cookie.
internal sealed class OperatorTickets(IMemoryCache cache) : ITicketStore
{
    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        string key = RandomNumberGenerator.GetHexString(64);
        await RenewAsync(key, ticket);
        return key;
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        cache.Set(key, ticket, ticket.Properties.ExpiresUtc!.Value);
        return Task.CompletedTask;
    }

    public Task<AuthenticationTicket?> RetrieveAsync(string key) =>
        Task.FromResult(cache.Get<AuthenticationTicket>(key));

    public Task RemoveAsync(string key)
    {
        cache.Remove(key);
        return Task.CompletedTask;
    }
}
