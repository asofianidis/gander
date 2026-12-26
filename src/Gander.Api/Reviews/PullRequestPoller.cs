using Gander.Api.Data;
using Gander.Api.GitHub;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>
/// Finds new pull requests on instances GitHub cannot send webhooks to. Elsewhere it looks once after starting and then
/// every hour, because GitHub does not send a webhook again when nobody was there to answer.
/// </summary>
public class PullRequestPoller(IServiceScopeFactory scopes, ILogger<PullRequestPoller> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var last = DateTime.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await IntervalAsync(scope.ServiceProvider.GetRequiredService<GanderDb>(), ct) is not { } interval || DateTime.UtcNow - last < interval) continue;
                last = DateTime.UtcNow;
                await PollAsync(scope.ServiceProvider, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception e)
            {
                log.LogError(e, "Polling failed");
            }
        }
    }

    /// <returns>Null when checking is off and webhooks were never set up, so nobody expects anything to happen.</returns>
    public static async Task<TimeSpan?> IntervalAsync(GanderDb db, CancellationToken ct)
    {
        var settings = await db.Settings.AsNoTracking().SingleAsync(ct);
        if (settings.PollingEnabled) return TimeSpan.FromMinutes(settings.PollIntervalMinutes);
        return await db.GitHubApps.AnyAsync(a => a.WebhookActive, ct) ? TimeSpan.FromHours(1) : null;
    }

    public async Task PollAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<GanderDb>();
        var github = services.GetRequiredService<GitHubClient>();
        var queue = services.GetRequiredService<ReviewQueue>();
        var checks = services.GetRequiredService<CheckRuns>();
        var tracker = services.GetRequiredService<PullTracker>();

        var repositories = await db.Repositories.Include(r => r.Installation)
            .Where(r => r.Enabled && r.Installation != null && !r.Installation.Suspended).ToListAsync(ct);
        foreach (var repo in repositories)
        {
            try
            {
                var known = await db.Reviews.Where(r => r.RepositoryId == repo.Id && !r.DryRun).Select(r => r.PrNumber).Distinct().ToListAsync(ct);
                var open = await github.ListOpenPullsAsync(repo, ct);
                foreach (var pull in open)
                {
                    // Turning a repository on should not review everything that was already open.
                    if (pull.CreatedAt.ToUniversalTime() >= repo.EnabledAt || known.Contains(pull.Number))
                        await queue.EnqueueAutomaticAsync(repo, pull, ct);
                    else if (!pull.Draft)
                        await checks.SkipAsync(repo, pull, "Opened before Gander was turned on", ct);
                }
                await tracker.CatchUpAsync(repo, open.Select(p => p.Number).ToHashSet(), ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // One bad repository must not stop the others from being checked.
                log.LogWarning(e, "Could not poll {Repository}", repo.FullName);
            }
        }
    }
}
