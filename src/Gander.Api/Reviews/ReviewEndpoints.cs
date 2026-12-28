using System.Security.Claims;
using System.Linq.Expressions;
using Gander.Api.Auth;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Gander.Api.Replies;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

public record StartReviewRequest(int RepositoryId, int PrNumber, bool DryRun, int? PromptId);
public record SeverityCounts(int Critical, int Major, int Minor, int Nit);
public record ReviewListItem(
    int Id, int RepositoryId, string Repository, int PrNumber, string PrTitle, string PrAuthor, string PrUrl, string HeadSha,
    ReviewTrigger Trigger, ReviewStatus Status, bool DryRun, RiskLevel? Risk, string? Model, double? CostUsd,
    DateTime QueuedAt, DateTime? StartedAt, DateTime? CompletedAt, SeverityCounts Findings);
public record FindingDto(
    int Id, string Path, int? StartLine, int? Line, Severity Severity, FindingCategory Category, string Title, string Body,
    string? Suggestion, string? CommentUrl, int ThumbsUp, int ThumbsDown,
    FindingState State, string? FixedInSha, string? ReplyError);
public record FindingStateRequest(FindingState State);
public record ReviewDetail(
    ReviewListItem Review, string? Summary, string? Error, string? Warning, int Additions, int Deletions, int FilesReviewed, int FilesSkipped, List<SkippedFile> SkippedFiles,
    int? PromptId, string? PromptName, int? PromptVersion, ProviderKind? ProviderKind, long InputTokens, long OutputTokens,
    int Attempts, DateTime? NextAttemptAt, DateTime? TextRemovedAt, string? RequestedBy, List<string> DroppedFindings, string? FallbackReason, bool Paused, List<FindingDto> Findings, List<FindingDto> EarlierFindings, List<ReviewListItem> OtherReviews);

/// <param name="SpentThisMonthUsd">Ignored when saving.</param>
public record SettingsDto(string? PublicUrl, bool PollingEnabled, int PollIntervalMinutes, double? MonthlyBudgetUsd, int? RetentionDays, double? SpentThisMonthUsd);

public static class ReviewEndpoints
{
    private const int PageSize = 25;

    public static void MapReviews(this RouteGroupBuilder api)
    {
        api.MapGet("/reviews", async (Access access, int? repositoryId, string? owner, string? status, string? risk, string? search, int? page) =>
        {
            var query = access.Reviews.AsNoTracking().Where(r => r.ComparisonId == null);
            if (repositoryId is not null) query = query.Where(r => r.RepositoryId == repositoryId);
            if (!string.IsNullOrEmpty(owner))
            {
                var owned = access.Repositories.OwnedBy(owner);
                query = query.Where(r => owned.Any(x => x.Id == r.RepositoryId));
            }
            if (ParseEnum<ReviewStatus>(status) is { } s) query = query.Where(r => r.Status == s);
            if (ParseEnum<RiskLevel>(risk) is { } k) query = query.Where(r => r.Risk == k);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var pattern = $"%{search.Trim().TrimStart('#')}%";
                query = query.Where(r => EF.Functions.Like(r.PrTitle, pattern) || EF.Functions.Like(r.PrAuthor, pattern)
                    || EF.Functions.Like(r.PrNumber.ToString(), pattern));
            }

            var number = Math.Max(page ?? 1, 1);
            return new
            {
                total = await query.CountAsync(),
                pageSize = PageSize,
                items = await query.OrderByDescending(r => r.Id).Skip((number - 1) * PageSize).Take(PageSize).Select(ListItem).ToListAsync(),
            };
        });

        api.MapGet("/reviews/{id:int}", async (int id, GanderDb db, Access access) =>
        {
            var r = await access.Reviews.AsNoTracking().Include(x => x.Prompt).Include(x => x.Findings).ThenInclude(f => f.Replies).SingleOrDefaultAsync(x => x.Id == id)
                ?? throw UserFacingException.NotFound("Review");
            var samePull = await db.Reviews.AsNoTracking().Where(x => x.RepositoryId == r.RepositoryId && x.PrNumber == r.PrNumber && x.ComparisonId == null)
                .OrderByDescending(x => x.Id).Take(50).Select(ListItem).ToListAsync();
            var item = samePull.SingleOrDefault(x => x.Id == id) ?? await db.Reviews.Where(x => x.Id == id).Select(ListItem).SingleAsync();
            var earlier = r.DryRun ? [] : await db.Findings.AsNoTracking().Include(f => f.Replies).Where(f => f.Review.RepositoryId == r.RepositoryId && f.Review.PrNumber == r.PrNumber
                    && !f.Review.DryRun && f.Review.Status == ReviewStatus.Completed && f.Review.TextRemovedAt == null && f.ReviewId < id && f.State == FindingState.Open)
                .OrderByDescending(f => f.Severity).ThenBy(f => f.Path).Take(100).ToListAsync();
            return new ReviewDetail(item, r.Summary, r.Error, r.Warning, r.Additions, r.Deletions, r.FilesReviewed, r.FilesSkipped, SkippedFile.Parse(r.SkippedFiles),
                r.PromptId, r.Prompt?.Name, r.PromptVersion, r.ProviderKind, r.InputTokens, r.OutputTokens, r.Attempts, r.NextAttemptAt, r.TextRemovedAt, r.RequestedBy, [.. r.DroppedFindings.Split('\n', StringSplitOptions.RemoveEmptyEntries)], r.FallbackReason,
                await db.PullStates.AnyAsync(p => p.RepositoryId == r.RepositoryId && p.PrNumber == r.PrNumber && p.Paused),
                r.Findings.OrderByDescending(f => f.Severity).ThenBy(f => f.Path).ThenBy(f => f.Line).Select(f => ToDto(f, r.PrUrl)).ToList(),
                earlier.Select(f => ToDto(f, r.PrUrl)).ToList(),
                samePull.Where(x => x.Id != id).ToList());
        });

        api.MapPost("/reviews", async (StartReviewRequest req, GanderDb db, GitHubClient github, ReviewQueue queue, SpendBudget budget, Access access, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var repo = await access.Repositories.Include(r => r.Installation).SingleOrDefaultAsync(r => r.Id == req.RepositoryId, ct)
                ?? throw UserFacingException.NotFound("Repository");
            if (req.PromptId is { } p && !await db.Prompts.AnyAsync(x => x.Id == p, ct)) throw UserFacingException.NotFound("Prompt");
            if (!await db.Providers.AnyAsync(ct)) throw new UserFacingException("Add an AI provider before running reviews.");
            if (await budget.UsedUpAsync(repo.Id, ct) is { } over) throw new UserFacingException(over);

            GhPull pull;
            try { pull = await github.GetPullAsync(repo, req.PrNumber, ct); }
            catch (GitHubException e) when (e.Status == System.Net.HttpStatusCode.NotFound)
            {
                throw UserFacingException.NotFound($"Pull request #{req.PrNumber}");
            }
            catch (GitHubException e) { throw new UserFacingException(e.Message, 502); }

            var review = await queue.EnqueueRequestedAsync(repo, pull, ReviewTrigger.Manual, req.DryRun, req.PromptId, await db.Users.Where(u => u.Id == principal.UserId()).Select(u => u.Name).SingleAsync(ct), ct);
            return new { review.Id };
        }).WithMetadata(new ReviewersAllowed());

        api.MapPost("/reviews/{id:int}/cancel", async (int id, GanderDb db, RunningReviews running, CheckRuns checks, Access access, CancellationToken ct) =>
        {
            await access.RequireReviewAsync(id, ct);
            var waiting = await db.Reviews.Where(r => r.Id == id && r.Status == ReviewStatus.Queued).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, ReviewStatus.Cancelled).SetProperty(r => r.CompletedAt, DateTime.UtcNow)
                .SetProperty(r => r.NextAttemptAt, (DateTime?)null).SetProperty(r => r.Checkpoint, (string?)null));
            if (waiting == 0 && !running.Cancel(id)) throw new UserFacingException("This review is not running, or is already being posted.", 409);
            // A running review reports its own end, but one waiting for another attempt has nobody to do it.
            if (waiting > 0) await checks.FinishAsync(await db.Reviews.Include(r => r.Repository.Installation).SingleAsync(r => r.Id == id, ct), ct);
            return Results.NoContent();
        }).WithMetadata(new Audited("Cancelled the review of {0}", (db, id) => db.Reviews.Where(r => r.Id == id).Select(r => r.Repository.FullName + " #" + r.PrNumber))).WithMetadata(new ReviewersAllowed());

        api.MapPut("/findings/{id:int}/state", async (int id, FindingStateRequest req, GanderDb db, FindingTracker tracker, CheckRuns checks, Access access, CancellationToken ct) =>
        {
            var finding = await db.Findings.Include(f => f.Review.Repository.Installation).SingleOrDefaultAsync(f => f.Id == id, ct)
                ?? throw UserFacingException.NotFound("Finding");
            await access.RequireReviewAsync(finding.ReviewId, ct);
            // The comment on GitHub is written again with the new state, and there is nothing left to write.
            if (finding.Review.TextRemovedAt is not null) throw new UserFacingException("The text of this finding was removed, so it can no longer be changed.", 409);
            await tracker.SetStateAsync([finding], req.State, null, ct);
            await checks.RefreshAsync(finding.Review.RepositoryId, finding.Review.PrNumber, ct);
            return Results.NoContent();
        }).WithMetadata(new Audited("Changed the state of a finding on {0}", (db, id) => db.Findings.Where(f => f.Id == id).Select(f => f.Path + " in " + f.Review.Repository.FullName + " #" + f.Review.PrNumber))).WithMetadata(new ReviewersAllowed());

        api.MapPost("/findings/{id:int}/reply", async (int id, GanderDb db, ReplySignal replies, Access access, CancellationToken ct) =>
        {
            var last = await db.ThreadReplies.Include(r => r.Finding.Review).Where(r => r.FindingId == id).OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
            if (last is null) throw UserFacingException.NotFound("Reply");
            await access.RequireReviewAsync(last.Finding.ReviewId, ct);
            if (last.Error is null || last.Finding.Review.TextRemovedAt is not null) throw new UserFacingException("There is nothing to try again.", 409);
            (last.Done, last.Error) = (false, null);
            await db.SaveChangesAsync(ct);
            replies.Set();
            return Results.NoContent();
        }).WithMetadata(new ReviewersAllowed());

        api.MapGet("/settings", async (GanderDb db, SpendBudget budget, CancellationToken ct) =>
        {
            var s = await db.Settings.AsNoTracking().SingleAsync();
            return new SettingsDto(s.PublicUrl, s.PollingEnabled, s.PollIntervalMinutes, s.MonthlyBudgetUsd, s.RetentionDays, await budget.SpentAsync(ct));
        });

        // The public URL is fixed when the GitHub App is created, so it is not editable here.
        api.MapPut("/settings", async (SettingsDto req, GanderDb db) =>
        {
            if (req.PollIntervalMinutes is < 1 or > 1440) throw new UserFacingException("Check every 1 to 1440 minutes.");
            if (req.MonthlyBudgetUsd is <= 0) throw new UserFacingException("The monthly budget must be more than zero. Leave it empty for no limit.");
            if (req.RetentionDays is < Retention.MinDays) throw new UserFacingException($"Keep review text for at least {Retention.MinDays} days.");
            var settings = await db.Settings.SingleAsync();
            // A different budget deserves its own warnings.
            if (settings.MonthlyBudgetUsd != req.MonthlyBudgetUsd) settings.LastBudgetAlert = null;
            (settings.PollingEnabled, settings.PollIntervalMinutes, settings.MonthlyBudgetUsd, settings.RetentionDays) =
                (req.PollingEnabled, req.PollIntervalMinutes, req.MonthlyBudgetUsd, req.RetentionDays);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).WithMetadata(new Audited("Changed settings"));
    }

    private static FindingDto ToDto(Finding f, string prUrl) => new(
        f.Id, f.Path, f.StartLine, f.Line, f.Severity, f.Category, f.Title, f.Body, f.Suggestion,
        f.GitHubCommentId is { } c ? $"{prUrl}#discussion_r{c}" : null, f.ThumbsUp, f.ThumbsDown, f.State, f.FixedInSha,
        f.Replies.MaxBy(r => r.Id)?.Error);

    // Query string binding is case-sensitive for enums, but the rest of the API uses camelCase names.
    private static T? ParseEnum<T>(string? value) where T : struct, Enum =>
        string.IsNullOrEmpty(value) ? null
        : Enum.TryParse<T>(value, ignoreCase: true, out var parsed) ? parsed
        : throw new UserFacingException($"Unknown filter value: {value}");

    private static readonly Expression<Func<Review, ReviewListItem>> ListItem = r => new ReviewListItem(
        r.Id, r.RepositoryId, r.Repository.FullName, r.PrNumber, r.PrTitle, r.PrAuthor, r.PrUrl, r.HeadSha, r.Trigger, r.Status, r.DryRun,
        r.Risk, r.Model, r.CostUsd, r.QueuedAt, r.StartedAt, r.CompletedAt, new SeverityCounts(
            r.Findings.Count(f => f.Severity == Severity.Critical), r.Findings.Count(f => f.Severity == Severity.Major),
            r.Findings.Count(f => f.Severity == Severity.Minor), r.Findings.Count(f => f.Severity == Severity.Nit)));
}
