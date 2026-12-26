using System.Net;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>Remembers which reviewed pull requests were merged, to show what went in with open findings.</summary>
public class PullTracker(GanderDb db, GitHubClient github)
{
    // Each one is a request. The rest get their turn the next time.
    private const int MaxLookups = 20;

    public async Task UpdateAsync(Repository repo, GhPull pull, CancellationToken ct)
    {
        if (await db.Reviews.AnyAsync(r => r.RepositoryId == repo.Id && r.PrNumber == pull.Number && !r.DryRun, ct))
            await SetAsync(repo, pull.Number, pull.State != "open", pull.MergedAt, ct);
    }

    /// <summary>Finds out what happened to pull requests GitHub sent no webhook about.</summary>
    public async Task CatchUpAsync(Repository repo, IReadOnlySet<int> open, CancellationToken ct)
    {
        foreach (var state in await db.PullStates.Where(p => p.RepositoryId == repo.Id && p.Closed).ToListAsync(ct))
            if (open.Contains(state.PrNumber)) (state.Closed, state.MergedAt) = (false, null);
        await db.SaveChangesAsync(ct);

        var since = DateTime.UtcNow.AddDays(-90);
        var unsure = await db.Findings.Serious().Where(f => f.Review.RepositoryId == repo.Id && f.Review.QueuedAt >= since
                && !db.PullStates.Any(p => p.RepositoryId == repo.Id && p.PrNumber == f.Review.PrNumber && p.Closed))
            .Select(f => f.Review.PrNumber).Distinct().OrderByDescending(n => n).ToListAsync(ct);
        foreach (var number in unsure.Where(n => !open.Contains(n)).Take(MaxLookups))
        {
            try
            {
                var pull = await github.GetPullAsync(repo, number, ct);
                await SetAsync(repo, number, pull.State != "open", pull.MergedAt, ct);
            }
            catch (GitHubException e) when (e.Status == HttpStatusCode.NotFound)
            {
                await SetAsync(repo, number, true, null, ct);
            }
        }
    }

    private async Task SetAsync(Repository repo, int number, bool closed, DateTime? mergedAt, CancellationToken ct)
    {
        var state = await db.PullStates.SingleOrDefaultAsync(p => p.RepositoryId == repo.Id && p.PrNumber == number, ct);
        if (state is null && !closed) return;
        if (state is null) db.PullStates.Add(state = new PullState { RepositoryId = repo.Id, PrNumber = number });
        (state.Closed, state.MergedAt) = (closed, mergedAt);
        await db.SaveChangesAsync(ct);
    }
}

public static class FindingQueries
{
    /// <summary>Posted findings worth stopping a merge for that nobody fixed or dismissed.</summary>
    public static IQueryable<Finding> Serious(this IQueryable<Finding> findings) => findings.Where(f => f.Severity >= Severity.Major && f.State == FindingState.Open
        && !f.Review.DryRun && f.Review.Status == ReviewStatus.Completed && f.Review.TextRemovedAt == null);
}
