using System.Security.Claims;
using System.Security.Cryptography;
using Gander.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Gander.Api.Auth;

/// <summary>Optional sign-in through an OpenID Connect provider, set up with environment variables.</summary>
public static class SingleSignOn
{
    public const string Scheme = "oidc";

    /// <summary>The label for the sign-in button, or null when this is not set up.</summary>
    public static string? Name(IConfiguration config) =>
        string.IsNullOrWhiteSpace(config["Oidc:Authority"]) ? null : config["Oidc:Name"] is { Length: > 0 } name ? name : "single sign-on";

    /// <summary>Only an environment variable can turn passwords off, so whoever runs the server can always turn them back on.</summary>
    public static bool AllowsPasswords(IConfiguration config) => Name(config) is null || !config.GetValue<bool>("Oidc:DisablePasswords");

    public static void AddSingleSignOn(this AuthenticationBuilder auth, IConfiguration config)
    {
        if (Name(config) is null) return;
        auth.AddOpenIdConnect(Scheme, o =>
        {
            o.Authority = config["Oidc:Authority"];
            o.ClientId = config["Oidc:ClientId"];
            o.ClientSecret = config["Oidc:ClientSecret"];
            o.CallbackPath = "/api/auth/oidc/callback";
            o.ResponseType = OpenIdConnectResponseType.Code;
            // The default posts back across sites, which needs cookies browsers only accept over HTTPS.
            o.ResponseMode = OpenIdConnectResponseMode.Query;
            o.CorrelationCookie.SameSite = o.NonceCookie.SameSite = SameSiteMode.Lax;
            o.CorrelationCookie.SecurePolicy = o.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.Scope.Add("email");
            o.MapInboundClaims = false;
            o.GetClaimsFromUserInfoEndpoint = true;
            o.ClaimActions.MapJsonKey("email_verified", "email_verified");
            o.Events.OnTicketReceived = async context =>
            {
                var services = context.HttpContext.RequestServices;
                var (user, error) = await FindUserAsync(context.Principal!, services.GetRequiredService<GanderDb>(), config, context.HttpContext.RequestAborted);
                if (user is null)
                {
                    context.HandleResponse();
                    Fail(context.Response, error!);
                    return;
                }
                context.Principal = AuthEndpoints.CreatePrincipal(user);
                context.Properties = new AuthenticationProperties { IsPersistent = true };
            };
            o.Events.OnRemoteFailure = context =>
            {
                context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SingleSignOn))
                    .LogWarning(context.Failure, "Single sign-on failed");
                context.HandleResponse();
                Fail(context.Response, "Signing in did not work. Try again, or ask an admin to check the server log.");
                return Task.CompletedTask;
            };
        });
    }

    private static void Fail(HttpResponse response, string message) => response.Redirect($"/?error={Uri.EscapeDataString(message)}");

    public static async Task<(User? User, string? Error)> FindUserAsync(ClaimsPrincipal principal, GanderDb db, IConfiguration config, CancellationToken ct)
    {
        var email = principal.FindFirstValue("email")?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(email)) return (null, "Your sign-in provider did not share an email address.");
        // Accounts are matched by email, so an address nobody checked would let its owner's account be taken over.
        var verified = string.Equals(principal.FindFirstValue("email_verified"), "true", StringComparison.OrdinalIgnoreCase);
        if (!verified && !config.GetValue<bool>("Oidc:TrustEmail")) return (null, "Your sign-in provider has not verified your email address.");

        if (await db.Users.SingleOrDefaultAsync(u => u.Email == email, ct) is { } existing) return (existing, null);

        var domains = (config["Oidc:AllowedDomains"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!domains.Contains(email[(email.LastIndexOf('@') + 1)..], StringComparer.OrdinalIgnoreCase))
            return (null, $"There is no account for {email}. Ask an admin to add you.");
        // The first account has to be the admin made during setup.
        if (!await db.Users.AnyAsync(ct)) return (null, "Create the admin account first.");

        var name = principal.FindFirstValue("name");
        var user = new User { Email = email, Name = string.IsNullOrWhiteSpace(name) ? email : name.Trim(), Role = UserRole.Member };
        AuthEndpoints.SetPassword(user, RandomNumberGenerator.GetHexString(64));
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return (user, null);
    }
}
