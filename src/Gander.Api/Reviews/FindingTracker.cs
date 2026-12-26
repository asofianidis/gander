using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;

namespace Gander.Api.Reviews;

/// <summary>Records what became of a finding, here and on GitHub.</summary>
public class FindingTracker(GanderDb db, GitHubClient github, ILogger<FindingTracker> log)
{
    /// <param name="findings">Tracked findings on one pull request, with their review, repository and installation.</param>
    /// <param name="sha">The commit that fixed them, when that is what happened.</param>
    public async Task SetStateAsync(IReadOnlyCollection<Finding> findings, FindingState state, string? sha, CancellationToken ct)
    {
        foreach (var f in findings) (f.State, f.FixedInSha, f.StateChangedAt) = (state, sha, DateTime.UtcNow);
        await db.SaveChangesAsync(ct);

        var posted = findings.Where(f => f.GitHubCommentId is not null).ToList();
        if (posted.Count == 0) return;
        var review = posted[0].Review;
        try
        {
            foreach (var f in posted) await github.UpdateReviewCommentAsync(review.Repository, f.GitHubCommentId!.Value, ReviewComment.Inline(f), ct);
            // Last, because GitHub may not allow it with the app's permissions. The comments already say what happened.
            if (state != FindingState.Open)
                await github.ResolveThreadsAsync(review.Repository, review.PrNumber, posted.Select(f => f.GitHubCommentId!.Value).ToHashSet(), ct);
        }
        catch (Exception e) when (e is GitHubException or HttpRequestException or UserFacingException)
        {
            log.LogWarning(e, "Could not update comments on {Repository}#{Number}", review.Repository.FullName, review.PrNumber);
        }
    }
}
