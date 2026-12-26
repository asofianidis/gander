using System.Net;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>Shows each review as a check on its commit. Never fails a review, since apps made before this lack the permission.</summary>
public class CheckRuns(GanderDb db, GitHubClient github, ILogger<CheckRuns> log)
{
    public Task StartAsync(Review review, CancellationToken ct) => GuardAsync(review, async () =>
    {
        if (review.DryRun || review.CheckRunId is not null) return;
        var url = await db.Settings.Select(s => s.PublicUrl).SingleAsync(ct);
        review.CheckRunId = await github.CreateCheckRunAsync(review.Repository, review.HeadSha, url is null ? null : $"{url}/reviews/{review.Id}", ct);
        await db.SaveChangesAsync(ct);
    }, ct);

    /// <summary>Reports how a finished review ended.</summary>
    public Task FinishAsync(Review review, CancellationToken ct) => GuardAsync(review, async () =>
    {
        if (review.CheckRunId is not { } id) return;
        var (conclusion, title) = await ConcludeAsync(review, ct);
        await github.CompleteCheckRunAsync(review.Repository, id, conclusion, title, ReviewComment.Clean(review.Summary ?? title), ct);
    }, ct);

    /// <summary>Brings the check up to date after somebody changes a finding.</summary>
    public async Task RefreshAsync(int repositoryId, int prNumber, CancellationToken ct)
    {
        var latest = await db.Reviews.Include(r => r.Repository.Installation)
            .Where(r => r.RepositoryId == repositoryId && r.PrNumber == prNumber && r.CheckRunId != null)
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        if (latest?.Status == ReviewStatus.Completed) await FinishAsync(latest, ct);
    }

    private async Task<(string Conclusion, string Title)> ConcludeAsync(Review review, CancellationToken ct)
    {
        var blockOn = review.Repository.BlockOn;
        // Whoever turned blocking on wants a review before merging, so having none does not pass.
        var without = blockOn is null ? "neutral" : "failure";
        switch (review.Status)
        {
            case ReviewStatus.Failed: return (without, "The review failed");
            case ReviewStatus.Skipped: return (without, "Not reviewed, the monthly budget is used up");
            case ReviewStatus.Cancelled: return ("cancelled", "The review was cancelled");
            case ReviewStatus.Superseded: return ("cancelled", "Replaced by a newer review");
        }

        var open = await db.Findings.Where(f => f.Review.RepositoryId == review.RepositoryId && f.Review.PrNumber == review.PrNumber && !f.Review.DryRun
            && f.Review.Status == ReviewStatus.Completed && f.Review.TextRemovedAt == null && f.State == FindingState.Open).Select(f => f.Severity).ToListAsync(ct);
        var blocking = blockOn is { } level ? open.Count(s => s >= level) : 0;
        if (blocking > 0) return ("failure", $"{Count(blocking)} to fix or dismiss before merging");
        if (open.Count > 0) return ("neutral", $"{Count(open.Count)} still open");
        return SkippedFile.Parse(review.SkippedFiles).Any(f => f.Missed) ? ("neutral", "Some files were not reviewed") : ("success", "No open findings");
    }

    private static string Count(int n) => $"{n} finding{(n == 1 ? "" : "s")}";

    private async Task GuardAsync(Review review, Func<Task> action, CancellationToken ct)
    {
        try { await action(); }
        catch (GitHubException e) when (e.Status == HttpStatusCode.Forbidden)
        {
            log.LogInformation("Review {ReviewId}: the GitHub App may not write checks. The GitHub page explains how to allow it", review.Id);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is (GitHubException or HttpRequestException or UserFacingException or OperationCanceledException))
        {
            log.LogWarning(e, "Review {ReviewId}: could not update the check", review.Id);
        }
    }
}
