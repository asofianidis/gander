using Gander.Api.Data;
using Gander.Api.GitHub;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>Finds new pull requests on instances GitHub cannot send webhooks to.</summary>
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
                var settings = await scope.ServiceProvider.GetRequiredService<GanderDb>().Settings.AsNoTracking().SingleAsync(ct);
                if (!settings.PollingEnabled || DateTime.UtcNow - last < TimeSpan.FromMinutes(settings.PollIntervalMinutes)) continue;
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

    public async Task PollAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<GanderDb>();
        var github = services.GetRequiredService<GitHubClient>();
        var queue = services.GetRequiredService<ReviewQueue>();
        var checks = services.GetRequiredService<CheckRuns>();

        var repositories = await db.Repositories.Include(r => r.Installation)
            .Where(r => r.Enabled && r.Installation != null && !r.Installation.Suspended).ToListAsync(ct);
        foreach (var repo in repositories)
        {
            try
            {
                var known = await db.Reviews.Where(r => r.RepositoryId == repo.Id && !r.DryRun).Select(r => r.PrNumber).Distinct().ToListAsync(ct);
                foreach (var pull in await github.ListOpenPullsAsync(repo, ct))
                {
                    // Turning a repository on should not review everything that was already open.
                    if (pull.CreatedAt.ToUniversalTime() >= repo.EnabledAt || known.Contains(pull.Number))
                        await queue.EnqueueAutomaticAsync(repo, pull, ct);
                    else if (!pull.Draft)
                        await checks.SkipAsync(repo, pull, "Opened before Gander was turned on", ct);
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // One bad repository must not stop the others from being checked.
                log.LogWarning(e, "Could not poll {Repository}", repo.FullName);
            }
        }
    }
}
