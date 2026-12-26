using System.Security.Claims;
using Gander.Api.Auth;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.GitHub;

public record ManifestRequest(string PublicUrl, string? Organization);
public record ManualAppRequest(long AppId, string PrivateKey, string? WebhookSecret);

public static class GitHubEndpoints
{
    public const string WebhookPath = "/api/webhooks/github";

    public static void MapGitHub(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/github");

        group.MapGet("", async (GanderDb db, Access access, IConfiguration config) =>
        {
            var app = await db.GitHubApps.AsNoTracking().SingleOrDefaultAsync();
            var webUrl = WebUrl(config);
            return new
            {
                app = app is null ? null : new
                {
                    app.AppId,
                    app.Name,
                    app.Slug,
                    app.OwnerLogin,
                    app.HtmlUrl,
                    app.WebhookActive,
                    app.CreatedAt,
                    installUrl = $"{webUrl}/{(webUrl == "https://github.com" ? "apps" : "github-apps")}/{app.Slug}/installations/new",
                },
                installations = await db.Installations.Where(i => access.IsAdmin || access.Repositories.Any(r => r.InstallationId == i.Id)).OrderBy(i => i.AccountLogin).Select(i => new
                {
                    i.Id,
                    i.AccountLogin,
                    i.AccountType,
                    i.AvatarUrl,
                    i.Suspended,
                    i.MissingAccess,
                    repositoryCount = access.Repositories.Count(r => r.InstallationId == i.Id),
                }).ToListAsync(),
            };
        });

        // Step 1 of GitHub's manifest flow: the browser posts this manifest to GitHub, which creates the app.
        group.MapPost("/manifest", async (ManifestRequest req, GanderDb db, IConfiguration config,
            IDataProtectionProvider protection, ClaimsPrincipal user) =>
        {
            if (!Uri.TryCreate(req.PublicUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new UserFacingException("Enter the full URL of this instance, including https://.");
            var baseUrl = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            var reachable = IsPublic(uri);

            var settings = await db.Settings.SingleAsync();
            settings.PublicUrl = baseUrl;
            // GitHub cannot deliver webhooks to a private address, so look for changes ourselves.
            settings.PollingEnabled = !reachable;
            await db.SaveChangesAsync();

            var manifest = new Dictionary<string, object>
            {
                ["name"] = $"Gander {Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3)).ToLowerInvariant()}",
                ["url"] = baseUrl,
                ["redirect_url"] = $"{baseUrl}/api/github/callback",
                ["setup_url"] = $"{baseUrl}/api/github/installed",
                ["setup_on_update"] = true,
                ["public"] = false,
                ["default_permissions"] = new { contents = "read", pull_requests = "write", checks = "write", issues = "read", metadata = "read", merge_queues = "read" },
            };
            if (reachable)
            {
                manifest["hook_attributes"] = new { url = baseUrl + WebhookPath, active = true };
                manifest["default_events"] = new[] { "pull_request", "pull_request_review_comment", "issue_comment", "repository", "merge_group" };
            }

            var state = StateProtector(protection).Protect($"{user.UserId()}:{(reachable ? 1 : 0)}", TimeSpan.FromHours(1));
            var path = string.IsNullOrWhiteSpace(req.Organization)
                ? "settings/apps/new"
                : $"organizations/{Uri.EscapeDataString(req.Organization.Trim())}/settings/apps/new";
            return new { action = $"{WebUrl(config)}/{path}?state={Uri.EscapeDataString(state)}", manifest };
        }).WithMetadata(new Audited("Started connecting a GitHub App"));

        // Step 2: GitHub sends the browser back with a one-time code for the new app's credentials.
        group.MapGet("/callback", async (string? code, string? state, GitHubClient github, GitHubConnection connection,
            IDataProtectionProvider protection, ClaimsPrincipal user, ILogger<GitHubClient> log, CancellationToken ct) =>
        {
            string[] parts;
            try { parts = StateProtector(protection).Unprotect(state ?? "").Split(':'); }
            catch (System.Security.Cryptography.CryptographicException) { return Failed("The setup link expired. Start again."); }
            if (parts[0] != user.UserId().ToString() || !user.IsInRole(nameof(UserRole.Admin)) || string.IsNullOrEmpty(code))
                return Failed("The setup link does not belong to this session. Start again.");

            try
            {
                var app = await github.ConvertManifestAsync(code, ct);
                await connection.SaveAppAsync(new GhAppInfo(app.Id, app.Slug, app.Name, app.Owner, app.HtmlUrl),
                    app.Pem, app.WebhookSecret, parts[1] == "1", ct);
                return Results.Redirect("/github?connected=1");
            }
            catch (Exception e) when (e is GitHubException or HttpRequestException or UserFacingException)
            {
                log.LogWarning(e, "Creating the GitHub App failed");
                return Failed(e.Message);
            }
        });

        group.MapGet("/installed", async (GitHubConnection connection, ILogger<GitHubClient> log, CancellationToken ct) =>
        {
            try { await connection.SyncAsync(ct); }
            catch (Exception e) when (e is GitHubException or HttpRequestException or UserFacingException)
            {
                log.LogWarning(e, "Syncing after installation failed");
                return Failed(e.Message);
            }
            return Results.Redirect("/repositories");
        });

        group.MapPost("/app", async (ManualAppRequest req, GitHubClient github, GitHubConnection connection, CancellationToken ct) =>
        {
            var info = await github.VerifyAppAsync(req.AppId, req.PrivateKey, ct);
            await connection.SaveAppAsync(info, req.PrivateKey, req.WebhookSecret, !string.IsNullOrEmpty(req.WebhookSecret), ct);
            await connection.SyncAsync(ct);
            return Results.NoContent();
        }).WithMetadata(new Audited("Connected a GitHub App"));

        group.MapPost("/sync", async (GitHubConnection connection, CancellationToken ct) =>
        {
            try { await connection.SyncAsync(ct); }
            catch (GitHubException e) { throw new UserFacingException(e.Message, 502); }
            return Results.NoContent();
        });

        group.MapDelete("/app", async (GitHubConnection connection, CancellationToken ct) =>
        {
            await connection.DisconnectAsync(ct);
            return Results.NoContent();
        }).WithMetadata(new Audited("Disconnected the GitHub App"));
    }

    public static bool IsPublic(Uri uri)
    {
        if (uri.IsLoopback || !uri.Host.Contains('.') || uri.Host.EndsWith(".local") || uri.Host.EndsWith(".internal")) return false;
        if (!System.Net.IPAddress.TryParse(uri.Host, out var ip)) return true;
        var b = ip.GetAddressBytes();
        return b.Length != 4 || !(b[0] == 10 || b[0] == 127 || (b[0] == 192 && b[1] == 168)
            || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 100 && b[1] is >= 64 and <= 127));
    }

    private static string WebUrl(IConfiguration config) => (config["GitHub:WebUrl"] ?? "https://github.com").TrimEnd('/');

    private static ITimeLimitedDataProtector StateProtector(IDataProtectionProvider provider) =>
        provider.CreateProtector("Gander.GitHubSetup").ToTimeLimitedDataProtector();

    private static IResult Failed(string message) => Results.Redirect($"/github?error={Uri.EscapeDataString(message)}");
}
