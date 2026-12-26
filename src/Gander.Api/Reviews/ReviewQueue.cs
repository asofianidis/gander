using Gander.Api.Data;
using Gander.Api.GitHub;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>Wakes the workers when there is something new to do.</summary>
public class ReviewSignal
{
    private readonly SemaphoreSlim _semaphore = new(0);
    public void Set() => _semaphore.Release();
    public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _semaphore.WaitAsync(timeout, ct);
}

/// <summary>What one side of a comparison runs with.</summary>
public record ComparedSetup(int PromptId, int ProviderId, string Model);

/// <summary>Decides which pull requests get reviewed. The queue itself is the Reviews table, so it survives restarts.</summary>
public class ReviewQueue(GanderDb db, ReviewSignal signal, RunningReviews running, CheckRuns checks)
{
    // GitHub can deliver the same webhook twice at once, and a poll can overlap with a webhook.
    private static readonly SemaphoreSlim Lock = new(1, 1);

    /// <summary>Queues a review for an opened or updated pull request if the repository's settings call for one.</summary>
    public async Task<Review?> EnqueueAutomaticAsync(Repository repo, GhPull pull, CancellationToken ct)
    {
        if (!repo.Enabled || pull.State != "open") return null;
        // Drafts cannot be merged, and get their review when they are ready.
        if (pull.Draft && !repo.ReviewDrafts) return null;
        if (pull.User?.Type == "Bot" && !repo.ReviewBots) return await SkipAsync("Pull requests from bots are not reviewed");
        if (repo.CollaboratorsOnly && !IsCollaborator(pull.AuthorAssociation)) return await SkipAsync("Pull requests from outside contributors are not reviewed");

        if (await db.PullStates.AnyAsync(p => p.RepositoryId == repo.Id && p.PrNumber == pull.Number && p.Paused, ct)) return await SkipAsync("Reviews are paused");

        await Lock.WaitAsync(ct);
        try
        {
            var earlier = await db.Reviews.Where(r => r.RepositoryId == repo.Id && r.PrNumber == pull.Number && !r.DryRun)
                .Select(r => new { r.HeadSha, r.Status }).ToListAsync(ct);
            if (earlier.Any(r => r.HeadSha == pull.Head.Sha)) return null;
            // A failed review left nothing behind, so the pull request still needs its first one.
            if (repo.ReviewOnPush || earlier.All(r => r.Status == ReviewStatus.Failed))
                return await AddAsync(repo, pull, earlier.Count > 0 ? ReviewTrigger.Push : ReviewTrigger.Opened, false, null, ct);
        }
        finally
        {
            Lock.Release();
        }
        return await SkipAsync("New commits are not reviewed");

        async Task<Review?> SkipAsync(string reason)
        {
            await checks.SkipAsync(repo, pull, reason, ct);
            return null;
        }
    }

    /// <summary>Queues a review someone asked for, whatever the repository's settings.</summary>
    public async Task<Review> EnqueueRequestedAsync(
        Repository repo, GhPull pull, ReviewTrigger trigger, bool dryRun, int? promptId, string? requestedBy, CancellationToken ct)
    {
        await Lock.WaitAsync(ct);
        try { return await AddAsync(repo, pull, trigger, dryRun, promptId, ct, requestedBy); }
        finally { Lock.Release(); }
    }

    /// <summary>Stops or restarts automatic reviews of one pull request. Restarting reviews what was missed.</summary>
    public async Task SetPausedAsync(Repository repo, int number, bool paused, GhPull? current, string? requestedBy, CancellationToken ct)
    {
        await Lock.WaitAsync(ct);
        try
        {
            var state = await db.PullStates.SingleOrDefaultAsync(p => p.RepositoryId == repo.Id && p.PrNumber == number, ct);
            if (state is null) db.PullStates.Add(state = new PullState { RepositoryId = repo.Id, PrNumber = number });
            state.Paused = paused;
            await db.SaveChangesAsync(ct);

            if (paused || current is not { State: "open" } || (current.Draft && !repo.ReviewDrafts)) return;
            if (await db.Reviews.AnyAsync(r => r.RepositoryId == repo.Id && r.PrNumber == number && !r.DryRun && r.HeadSha == current.Head.Sha
                && (r.Status == ReviewStatus.Completed || r.Status == ReviewStatus.Queued || r.Status == ReviewStatus.Running), ct)) return;
            await AddAsync(repo, current, ReviewTrigger.Push, false, null, ct, requestedBy);
        }
        finally { Lock.Release(); }
    }

    /// <summary>Queues both sides of a comparison as dry runs.</summary>
    public async Task<int> EnqueueComparisonAsync(Repository repo, List<GhPull> pulls, ComparedSetup a, ComparedSetup b, CancellationToken ct)
    {
        var comparison = new Comparison { RepositoryId = repo.Id };
        foreach (var pull in pulls)
        {
            foreach (var (variant, setup) in new[] { (Variant.A, a), (Variant.B, b) })
            {
                var review = Create(repo, pull, ReviewTrigger.Manual, true, setup.PromptId);
                (review.Variant, review.ProviderId, review.RequestedModel) = (variant, setup.ProviderId, setup.Model);
                comparison.Reviews.Add(review);
            }
        }
        db.Comparisons.Add(comparison);
        await db.SaveChangesAsync(ct);
        foreach (var _ in comparison.Reviews) signal.Set();
        return comparison.Id;
    }

    public static bool IsCollaborator(string association) => association is "OWNER" or "MEMBER" or "COLLABORATOR";

    private async Task<Review> AddAsync(Repository repo, GhPull pull, ReviewTrigger trigger, bool dryRun, int? promptId, CancellationToken ct, string? requestedBy = null)
    {
        if (!dryRun)
        {
            // Only the newest version of a pull request is worth reviewing.
            await db.Reviews.Where(r => r.RepositoryId == repo.Id && r.PrNumber == pull.Number && !r.DryRun && r.Status == ReviewStatus.Queued)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ReviewStatus.Superseded), ct);
        }

        var review = Create(repo, pull, trigger, dryRun, promptId);
        review.RequestedBy = requestedBy;
        db.Reviews.Add(review);
        await db.SaveChangesAsync(ct);
        if (!dryRun)
        {
            // Stopping it now saves the rest of its cost. Its result would be thrown away.
            foreach (var id in await db.Reviews.Where(r => r.RepositoryId == repo.Id && r.PrNumber == pull.Number && !r.DryRun && r.Status == ReviewStatus.Running)
                .Select(r => r.Id).ToListAsync(ct)) running.Cancel(id);
        }
        signal.Set();
        return review;
    }

    private static Review Create(Repository repo, GhPull pull, ReviewTrigger trigger, bool dryRun, int? promptId) => new()
    {
        RepositoryId = repo.Id,
        PrNumber = pull.Number,
        PrTitle = pull.Title,
        PrAuthor = pull.Author,
        PrUrl = pull.HtmlUrl,
        HeadSha = pull.Head.Sha,
        Additions = pull.Additions,
        Deletions = pull.Deletions,
        Trigger = trigger,
        DryRun = dryRun,
        PromptId = promptId,
        Status = ReviewStatus.Queued,
    };
}
