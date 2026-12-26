using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.GitHub;

/// <summary>Stores the app credentials and mirrors its installations and repositories.</summary>
public class GitHubConnection(GanderDb db, GitHubClient github, SecretProtector secrets)
{
    private static readonly SemaphoreSlim SyncLock = new(1, 1);

    public async Task SaveAppAsync(GhAppInfo info, string privateKey, string? webhookSecret, bool webhookActive, CancellationToken ct)
    {
        if (await db.GitHubApps.AnyAsync(ct))
            throw new UserFacingException("A GitHub App is already connected. Disconnect it first.", 409);
        db.GitHubApps.Add(new GitHubApp
        {
            AppId = info.Id,
            Slug = info.Slug,
            Name = info.Name,
            OwnerLogin = info.Owner.Login,
            HtmlUrl = info.HtmlUrl,
            EncryptedPrivateKey = secrets.Protect(privateKey),
            EncryptedWebhookSecret = string.IsNullOrEmpty(webhookSecret) ? null : secrets.Protect(webhookSecret),
            WebhookActive = webhookActive,
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        await db.Installations.ExecuteDeleteAsync(ct);
        await db.GitHubApps.ExecuteDeleteAsync(ct);
    }

    /// <summary>Apps made by an earlier version lack what later features need, and only their owner can add it.</summary>
    private static IEnumerable<string> Missing(GhInstallation installation, bool webhookActive)
    {
        if (installation.Permissions is { } p && p.GetValueOrDefault("checks") != "write") yield return "Checks: Read and write";
        if (webhookActive && installation.Events?.Contains("pull_request_review_comment") == false) yield return "the Pull request review comment event";
    }

    public async Task SyncAsync(CancellationToken ct)
    {
        // Several webhooks can arrive together, and overlapping syncs would insert the same rows.
        await SyncLock.WaitAsync(ct);
        try
        {
            var webhookActive = await db.GitHubApps.AnyAsync(a => a.WebhookActive, ct);
            var defaults = await RepositoryDefaults.GetAsync(db, ct);
            var remote = await github.ListInstallationsAsync(ct);
            var local = await db.Installations.Include(i => i.Repositories).ToListAsync(ct);
            var repositories = await db.Repositories.ToDictionaryAsync(r => r.GitHubId, ct);

            db.Installations.RemoveRange(local.Where(l => remote.All(r => r.Id != l.GitHubId)));

            foreach (var item in remote)
            {
                var installation = local.SingleOrDefault(l => l.GitHubId == item.Id);
                if (installation is null)
                {
                    installation = new Installation { GitHubId = item.Id, AccountLogin = "", AccountType = "" };
                    db.Installations.Add(installation);
                }

                installation.AccountLogin = item.Account.Login;
                installation.AccountType = item.Account.Type;
                installation.AvatarUrl = item.Account.AvatarUrl;
                installation.Suspended = item.SuspendedAt is not null;
                installation.MissingAccess = string.Join('\n', Missing(item, webhookActive));
                // GitHub refuses tokens for suspended installations, so keep what we already know.
                if (installation.Suspended) continue;

                var accessible = await github.ListRepositoriesAsync(item.Id, ct);
                var ids = accessible.Select(r => r.Id).ToHashSet();
                foreach (var gone in installation.Repositories.Where(r => !ids.Contains(r.GitHubId)).ToList())
                    gone.Installation = null;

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

                    entity.Installation = installation;
                    entity.FullName = repo.FullName;
                    entity.Private = repo.Private;
                    entity.DefaultBranch = repo.DefaultBranch ?? "main";
                }
            }

            await db.SaveChangesAsync(ct);
        }
        finally
        {
            SyncLock.Release();
        }
    }
}
