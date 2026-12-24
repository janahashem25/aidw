using System.Security.Claims;
using Aidw.Domain.Projects;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace Aidw.Api.Auth;

public sealed class AuthOptions
{
    public const string Section = "Auth";
    /// <summary>Allows POST /auth/dev-login. Only honored in the Development environment.</summary>
    public bool EnableDevLogin { get; set; }
    /// <summary>GitHub logins that become platform Admins on first sign-in.</summary>
    public string[] AdminGitHubLogins { get; set; } = [];
    /// <summary>GitHub logins allowed to sign in as members. Everyone else is refused.</summary>
    public string[] AllowedGitHubLogins { get; set; } = [];
    public GitHubOptions GitHub { get; set; } = new();
}

public sealed class GitHubOptions
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
}

public static class AidwClaims
{
    public const string UserId = "aidw:uid";
}

/// <summary>The signed-in user, loaded fresh from the database on each request.</summary>
public sealed record CurrentUser(Guid Id, string Login, string? Name, PlatformRole PlatformRole)
{
    public bool IsAdmin => PlatformRole == PlatformRole.Admin;

    public static async Task<CurrentUser?> LoadAsync(HttpContext http)
    {
        if (http.Items.TryGetValue(typeof(CurrentUser), out var cached)) return (CurrentUser?)cached;
        CurrentUser? user = null;
        if (Guid.TryParse(http.User.FindFirstValue(AidwClaims.UserId), out var id))
        {
            var db = http.RequestServices.GetRequiredService<AidwDbContext>();
            user = await db.Users.AsNoTracking()
                .Where(u => u.Id == id && u.IsAllowed)
                .Select(u => new CurrentUser(u.Id, u.Login, u.Name, u.PlatformRole))
                .SingleOrDefaultAsync(http.RequestAborted);
        }
        http.Items[typeof(CurrentUser)] = user;
        return user;
    }
}

public static class AuthSetup
{
    public static IServiceCollection AddAidwAuth(this IServiceCollection services, IConfiguration config)
    {
        var opts = config.GetSection(AuthOptions.Section).Get<AuthOptions>() ?? new AuthOptions();
        services.Configure<AuthOptions>(config.GetSection(AuthOptions.Section));

        var auth = services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.Cookie.Name = "aidw";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                o.ExpireTimeSpan = TimeSpan.FromHours(12);
                o.SlidingExpiration = true;
                // An API answers 401/403 instead of redirecting to a sign-in page.
                o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
                o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
            });

        if (!string.IsNullOrWhiteSpace(opts.GitHub.ClientId))
        {
            auth.AddGitHub(o =>
            {
                o.ClientId = opts.GitHub.ClientId;
                o.ClientSecret = opts.GitHub.ClientSecret;
                o.CallbackPath = "/auth/github/callback";
                o.Scope.Add("read:user");
                o.Events.OnCreatingTicket = async ctx =>
                {
                    var githubId = long.Parse(ctx.Identity!.FindFirst(ClaimTypes.NameIdentifier)!.Value);
                    var login = ctx.Identity.FindFirst(ClaimTypes.Name)?.Value ?? "";
                    var name = ctx.Identity.FindFirst("urn:github:name")?.Value;
                    var user = await UpsertAllowedUserAsync(ctx.HttpContext.RequestServices, githubId, login, name, opts, ctx.HttpContext.RequestAborted);
                    if (user is null)
                    {
                        ctx.Fail($"GitHub user {login} is not allowed to sign in.");
                        return;
                    }
                    ctx.Identity.AddClaim(new Claim(AidwClaims.UserId, user.Id.ToString()));
                };
            });
        }

        services.AddAuthorization();
        return services;
    }

    /// <summary>Signs in only users who already exist and are allowed, or whose login is on an allowlist.</summary>
    internal static async Task<User?> UpsertAllowedUserAsync(IServiceProvider sp, long githubId, string login, string? name, AuthOptions opts, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AidwDbContext>();
        var user = await db.Users.SingleOrDefaultAsync(u => u.GitHubUserId == githubId, ct);
        var isAdmin = opts.AdminGitHubLogins.Contains(login, StringComparer.OrdinalIgnoreCase);
        var isAllowed = isAdmin || opts.AllowedGitHubLogins.Contains(login, StringComparer.OrdinalIgnoreCase);

        if (user is null)
        {
            if (!isAllowed) return null;
            user = new User { GitHubUserId = githubId, Login = login, Name = name, PlatformRole = isAdmin ? PlatformRole.Admin : PlatformRole.Member };
            db.Users.Add(user);
        }
        else
        {
            if (!user.IsAllowed) return null;
            user.Login = login;
            user.Name = name ?? user.Name;
            if (isAdmin) user.PlatformRole = PlatformRole.Admin;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await sp.GetRequiredService<AuditWriter>().AppendAsync(new AuditEntry("User", login, "auth.sign-in", $"user:{user.Id}"), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return user;
    }

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth");

        group.MapGet("/github/login", (string? returnUrl) =>
            TypedResults.Challenge(new AuthenticationProperties { RedirectUri = SafeReturnUrl(returnUrl) }, ["GitHub"]));

        group.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return TypedResults.NoContent();
        });

        // Local development only: sign in as a platform Admin without GitHub.
        group.MapPost("/dev-login", async (DevLoginRequest req, HttpContext http, IHostEnvironment env, Microsoft.Extensions.Options.IOptions<AuthOptions> options) =>
        {
            // Three conditions: Development environment, EnableDevLogin, and AIDW_ENABLE_DEV_LOGIN=1 in the process environment.
            if (!env.IsDevelopment() || !options.Value.EnableDevLogin || !DevLoginEnabledByEnvironment) return Results.NotFound();
            var login = string.IsNullOrWhiteSpace(req.Login) ? "dev" : req.Login.Trim();
            var devOptions = new AuthOptions { AdminGitHubLogins = [login] };
            // Negative IDs never collide with real GitHub accounts.
            var fakeGitHubId = -(Convert.ToInt64(Domain.Common.Hashing.Sha256(login.ToLowerInvariant())[..14], 16) + 1);
            var user = await UpsertAllowedUserAsync(http.RequestServices, fakeGitHubId, login, login, devOptions, http.RequestAborted);
            var identity = new ClaimsIdentity(
                [new Claim(AidwClaims.UserId, user!.Id.ToString()), new Claim(ClaimTypes.Name, login)],
                CookieAuthenticationDefaults.AuthenticationScheme);
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            return Results.Ok(new { user.Id, user.Login, PlatformRole = user.PlatformRole.ToString() });
        });
    }

    public const string DevLoginVariable = "AIDW_ENABLE_DEV_LOGIN";

    public static bool DevLoginEnabledByEnvironment => Environment.GetEnvironmentVariable(DevLoginVariable) == "1";

    private static string SafeReturnUrl(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal) ? returnUrl : "/";
}

public sealed record DevLoginRequest(string? Login);
