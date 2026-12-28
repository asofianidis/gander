using System.Net;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Gander.Api.Reviews;

/// <summary>
/// Shows each review as a check on its commit. Never fails a review, since apps made before this lack the permission.
/// Commits that are not reviewed get one too: if the check is required, GitHub would wait for it forever.
/// </summary>
public class CheckRuns(GanderDb db, GitHubClient github, IMemoryCache cache, ILogger<CheckRuns> log)
{
    public async Task StartAsync(Review review, CancellationToken ct)
    {
        if (review.DryRun || review.CheckRunId is not null) return;
        await GuardAsync(review.Repository, review.PrNumber, async () =>
        {
            review.CheckRunId = await github.CreateCheckRunAsync(review.Repository, review.HeadSha, review.PrNumber, await UrlAsync(review, ct), ct);
            await db.SaveChangesAsync(ct);
        }, ct);
    }

    /// <summary>Reports how a finished review ended.</summary>
    public async Task FinishAsync(Review review, CancellationToken ct)
    {
        // Without a check there is nothing to end, but a result still has to be reported.
        if (review.DryRun || (review.CheckRunId is null && review.Status is ReviewStatus.Cancelled or ReviewStatus.Superseded)) return;
        var reported = await GuardAsync(review.Repository, review.PrNumber, async () =>
        {
            var (conclusion, title) = await ConcludeAsync(review, ct);
            var summary = ReviewComment.Clean(review.Summary ?? title);
            if (review.CheckRunId is { } id)
            {
                try
                {
                    await github.CompleteCheckRunAsync(review.Repository, id, conclusion, title, summary, ct);
                    return;
                }
                catch (GitHubException e) when (e.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound && !e.Transient)
                {
                    // Only the app that made a check can change it, and another one may have taken over the repository since.
                    log.LogInformation("Review {ReviewId}: GitHub refused to change the check, so making a new one", review.Id);
                }
            }
            review.CheckRunId = await github.CreateCheckRunAsync(review.Repository, review.HeadSha, review.PrNumber, await UrlAsync(review, ct), ct, (conclusion, title, summary));
        }, ct);
        review.CheckPending = !reported;
        await db.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>Reports results GitHub could not be told about at the time, which would leave the check running forever.</summary>
    public async Task FinishPendingAsync(CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddDays(-1);
        foreach (var review in await db.Reviews.Include(r => r.Repository.Installation).Where(r => r.CheckPending && r.CompletedAt >= since).ToListAsync(ct))
            await FinishAsync(review, ct);
    }

    /// <summary>Puts a finished check on a commit that will not be reviewed, once.</summary>
    /// <param name="reason">Shown as the title when nothing else is wrong.</param>
    public Task SkipAsync(Repository repo, GhPull pull, string reason, CancellationToken ct) => GuardAsync(repo, pull.Number, async () =>
    {
        // Polling comes back to the same commit every few minutes.
        var key = $"check:{repo.Id}:{pull.Head.Sha}";
        if (cache.TryGetValue(key, out _)) return;
        if (!await github.HasCheckRunAsync(repo, pull.Head.Sha, ct)) await CarryOverAsync(repo, pull, reason, ct);
        cache.Set(key, true, TimeSpan.FromDays(1));
    }, ct);

    /// <summary>Brings the check up to date after somebody changes a finding.</summary>
    public async Task RefreshAsync(int repositoryId, int prNumber, CancellationToken ct)
    {
        var latest = await db.Reviews.Include(r => r.Repository.Installation)
            .Where(r => r.RepositoryId == repositoryId && r.PrNumber == prNumber && r.CheckRunId != null)
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        if (latest?.Status != ReviewStatus.Completed) return;
        await FinishAsync(latest, ct);
        await GuardAsync(latest.Repository, prNumber, async () =>
        {
            // Later commits may not have been reviewed, and then theirs is the check that counts.
            var pull = await github.GetPullAsync(latest.Repository, prNumber, ct);
            if (pull.State == "open" && !await db.Reviews.AnyAsync(r => r.RepositoryId == repositoryId && r.PrNumber == prNumber && !r.DryRun && r.HeadSha == pull.Head.Sha, ct))
                await CarryOverAsync(latest.Repository, pull, "The latest commits were not reviewed", ct);
        }, ct);
    }

    /// <summary>Lets a merge queue go on. Its commits combine pull requests that already had to pass on their own.</summary>
    public Task PassQueueAsync(Repository repo, string sha, CancellationToken ct) => GuardAsync(repo, null, async () =>
    {
        const string title = "Reviewed before joining the merge queue";
        await github.CreateCheckRunAsync(repo, sha, null, null, ct, ("success", title, title));
    }, ct);

    private async Task CarryOverAsync(Repository repo, GhPull pull, string reason, CancellationToken ct)
    {
        var blocking = Blocking(repo, await OpenAsync(repo.Id, pull.Number, ct));
        var (conclusion, title) = blocking > 0 ? ("failure", $"{Count(blocking)} to fix or dismiss before merging") : ("neutral", reason);
        // Anyone with access can pause, and that must not be a way around a required review.
        if (blocking == 0 && repo.BlockOn is not null && await db.PullStates.AnyAsync(p => p.RepositoryId == repo.Id && p.PrNumber == pull.Number && p.Paused, ct))
            (conclusion, title) = ("failure", "Reviews are paused, and this commit was not reviewed");
        await github.CreateCheckRunAsync(repo, pull.Head.Sha, pull.Number, null, ct, (conclusion, title, reason));
    }

    private async Task<(string Conclusion, string Title)> ConcludeAsync(Review review, CancellationToken ct)
    {
        // Whoever turned blocking on wants a review before merging, so having none does not pass.
        var without = review.Repository.BlockOn is null ? "neutral" : "failure";
        switch (review.Status)
        {
            case ReviewStatus.Failed: return (without, "The review failed");
            case ReviewStatus.Skipped: return (without, "Not reviewed, the monthly budget is used up");
            case ReviewStatus.Cancelled: return ("cancelled", "The review was cancelled");
            case ReviewStatus.Superseded: return ("cancelled", "Replaced by a newer review");
        }

        var open = await OpenAsync(review.RepositoryId, review.PrNumber, ct);
        var blocking = Blocking(review.Repository, open);
        if (blocking > 0) return ("failure", $"{Count(blocking)} to fix or dismiss before merging");
        if (open.Count > 0) return ("neutral", $"{Count(open.Count)} still open");
        return SkippedFile.Parse(review.SkippedFiles).Any(f => f.Missed) ? ("neutral", "Some files were not reviewed") : ("success", "No open findings");
    }

    private Task<List<Severity>> OpenAsync(int repositoryId, int prNumber, CancellationToken ct) =>
        db.Findings.Where(f => f.Review.RepositoryId == repositoryId && f.Review.PrNumber == prNumber && !f.Review.DryRun
            && f.Review.Status == ReviewStatus.Completed && f.Review.TextRemovedAt == null && f.State == FindingState.Open).Select(f => f.Severity).ToListAsync(ct);

    private static int Blocking(Repository repo, List<Severity> open) => repo.BlockOn is { } level ? open.Count(s => s >= level) : 0;

    private async Task<string?> UrlAsync(Review review, CancellationToken ct) =>
        await db.Settings.Select(s => s.PublicUrl).SingleAsync(ct) is { } url ? $"{url}/reviews/{review.Id}" : null;

    private static string Count(int n) => $"{n} finding{(n == 1 ? "" : "s")}";

    /// <returns>False when it is worth trying again later.</returns>
    private async Task<bool> GuardAsync(Repository repo, int? number, Func<Task> action, CancellationToken ct)
    {
        try
        {
            await action();
            return true;
        }
        catch (GitHubException e) when (e.Status == HttpStatusCode.Forbidden && !e.Transient)
        {
            log.LogInformation("{Repository}#{Number}: the GitHub App may not write checks. The GitHub page explains how to allow it", repo.FullName, number);
            return true;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is (GitHubException or HttpRequestException or UserFacingException or OperationCanceledException))
        {
            log.LogWarning(e, "{Repository}#{Number}: could not update the check", repo.FullName, number);
            return false;
        }
    }
}

/// <summary>Reports check results that did not get through the first time.</summary>
public class CheckRunWorker(IServiceScopeFactory scopes, ILogger<CheckRunWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<CheckRuns>().FinishPendingAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogError(e, "Reporting unfinished checks failed"); }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
