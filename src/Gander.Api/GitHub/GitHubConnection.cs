using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.GitHub;

/// <param name="AppId">Our id for the app, not GitHub's.</param>
public record SyncFailure(int AppId, string Message);

/// <summary>Stores the credentials of the apps and mirrors their installations and repositories.</summary>
public class GitHubConnection(GanderDb db, GitHubClient github, SecretProtector secrets, ILogger<GitHubConnection> log)
{
    private static readonly SemaphoreSlim SyncLock = new(1, 1);

    public async Task<GitHubApp> SaveAppAsync(GhAppInfo info, string privateKey, string? webhookSecret, bool webhookActive, CancellationToken ct)
    {
        if (await db.GitHubApps.AnyAsync(a => a.AppId == info.Id, ct))
            throw new UserFacingException("That GitHub App is already connected. Disconnect it first to change its credentials.", 409);
        var app = new GitHubApp
        {
            AppId = info.Id,
            Slug = info.Slug,
            Name = info.Name,
            OwnerLogin = info.Owner.Login,
            HtmlUrl = info.HtmlUrl,
            EncryptedPrivateKey = secrets.Protect(privateKey),
            EncryptedWebhookSecret = string.IsNullOrEmpty(webhookSecret) ? null : secrets.Protect(webhookSecret),
            WebhookActive = webhookActive,
        };
        db.GitHubApps.Add(app);
        await db.SaveChangesAsync(ct);
        return app;
    }

    public async Task DisconnectAsync(int id, CancellationToken ct)
    {
        // A sync that is under way would try to save installations of an app that is gone.
        await SyncLock.WaitAsync(ct);
        try
        {
            // Its installations go with it, and their repositories stay without access.
            if (await db.GitHubApps.Where(a => a.Id == id).ExecuteDeleteAsync(ct) == 0) throw UserFacingException.NotFound("GitHub App");
        }
        finally
        {
            SyncLock.Release();
        }

        // Another app may be able to take over some of the repositories. The app is gone whether or not that works.
        try
        {
            if (await db.GitHubApps.AnyAsync(CancellationToken.None)) await SyncAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Syncing after disconnecting a GitHub App failed");
            db.ChangeTracker.Clear(); // Or the next save in this request would try the same changes again.
        }
    }

    /// <summary>Apps made by an earlier version lack what later features need, and only their owner can add it.</summary>
    private static IEnumerable<string> Missing(GhInstallation installation, bool webhookActive)
    {
        if (installation.Permissions is { } p && p.GetValueOrDefault("checks") != "write") yield return "Checks: Read and write";
        if (webhookActive && installation.Events?.Contains("pull_request_review_comment") == false) yield return "the Pull request review comment event";
    }

    /// <summary>Updates what every app can see. An app that fails keeps what we already know, and does not hold up the others.</summary>
    public async Task<List<SyncFailure>> SyncAsync(CancellationToken ct)
    {
        // Several webhooks can arrive together, and overlapping syncs would insert the same rows.
        await SyncLock.WaitAsync(ct);
        try
        {
            var apps = await db.GitHubApps.AsNoTracking().OrderBy(a => a.Id).ToListAsync(ct);
            if (apps.Count == 0) throw new UserFacingException("Connect a GitHub App first.");
            var defaults = await RepositoryDefaults.GetAsync(db, ct);
            var local = await db.Installations.Include(i => i.Repositories).ToListAsync(ct);
            var repositories = await db.Repositories.ToDictionaryAsync(r => r.GitHubId, ct);
            var failures = new List<SyncFailure>();
            var unusable = new HashSet<int>();
            var granted = new List<(Installation Installation, List<GhRepository> Repositories)>();

            foreach (var app in apps)
            {
                // Null when suspended: GitHub refuses tokens then, so keep what we already know.
                var remote = new List<(GhInstallation Item, List<GhRepository>? Repositories)>();
                try
                {
                    List<GhInstallation> installations;
                    try { installations = await github.ListInstallationsAsync(app, ct); }
                    catch (Exception e) when (e is GitHubException { Status: HttpStatusCode.Unauthorized or HttpStatusCode.NotFound } or CryptographicException or ArgumentException)
                    {
                        unusable.Add(app.Id); // Deleted on GitHub, or its key does not work.
                        throw;
                    }
                    foreach (var item in installations)
                        remote.Add((item, item.SuspendedAt is null ? await github.ListRepositoriesAsync(app, item.Id, ct) : null));
                }
                catch (Exception e) when (!ct.IsCancellationRequested
                    && e is (GitHubException or HttpRequestException or OperationCanceledException or JsonException or CryptographicException or ArgumentException))
                {
                    log.LogWarning(e, "Could not sync the GitHub App {App}", app.Name);
                    failures.Add(new SyncFailure(app.Id, $"Could not sync {app.Name}: {(e is CryptographicException or ArgumentException
                        ? "Its stored key cannot be read. Disconnect the app and connect it again." : e.Message)}"));
                    continue;
                }

                foreach (var removed in local.Where(l => l.GitHubAppId == app.Id && remote.All(r => r.Item.Id != l.GitHubId)))
                {
                    foreach (var repo in removed.Repositories.ToList()) repo.Installation = null;
                    db.Installations.Remove(removed);
                }

                foreach (var (item, accessible) in remote)
                {
                    var installation = local.SingleOrDefault(l => l.GitHubId == item.Id);
                    if (installation is null)
                    {
                        installation = new Installation { GitHubId = item.Id, GitHubAppId = app.Id, AccountLogin = "", AccountType = "" };
                        db.Installations.Add(installation);
                    }

                    installation.AccountLogin = item.Account.Login;
                    installation.AccountType = item.Account.Type;
                    installation.AvatarUrl = item.Account.AvatarUrl;
                    installation.Suspended = item.SuspendedAt is not null;
                    installation.MissingAccess = string.Join('\n', Missing(item, app.WebhookActive));
                    if (accessible is null) continue;

                    var ids = accessible.Select(r => r.Id).ToHashSet();
                    foreach (var gone in installation.Repositories.Where(r => !ids.Contains(r.GitHubId)).ToList())
                        gone.Installation = null;
                    granted.Add((installation, accessible));
                }
            }

            // Only now is it known which repositories every app gave up.
            foreach (var (installation, accessible) in granted)
            {
                foreach (var repo in accessible)
                {
                    if (!repositories.TryGetValue(repo.Id, out var entity))
                    {
                        entity = new Repository { GitHubId = repo.Id, FullName = repo.FullName };
                        // Anyone can open a pull request on a public repository, and each review costs money.
                        (defaults with { CollaboratorsOnly = defaults.CollaboratorsOnly || !repo.Private }).ApplyTo(entity);
                        repositories[repo.Id] = entity;
                        db.Repositories.Add(entity);
                    }

                    // When two apps can see a repository, the first keeps it. Otherwise both would review each pull request.
                    if (entity.Installation is null or { Suspended: true } || unusable.Contains(entity.Installation.GitHubAppId)) entity.Installation = installation;
                    entity.FullName = repo.FullName;
                    entity.Private = repo.Private;
                    entity.DefaultBranch = repo.DefaultBranch ?? "main";
                }
            }

            await db.SaveChangesAsync(ct);
            return failures;
        }
        finally
        {
            SyncLock.Release();
        }
    }
}
