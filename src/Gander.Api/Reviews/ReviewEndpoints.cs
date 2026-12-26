using System.Linq.Expressions;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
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
    string? Suggestion, string? CommentUrl, int ThumbsUp, int ThumbsDown);
public record ReviewDetail(
    ReviewListItem Review, string? Summary, string? Error, int Additions, int Deletions, int FilesReviewed, int FilesSkipped, List<SkippedFile> SkippedFiles,
    int? PromptId, string? PromptName, int? PromptVersion, ProviderKind? ProviderKind, long InputTokens, long OutputTokens,
    int Attempts, DateTime? NextAttemptAt, List<FindingDto> Findings, List<ReviewListItem> OtherReviews);

public record SettingsDto(string? PublicUrl, bool PollingEnabled, int PollIntervalMinutes);

public static class ReviewEndpoints
{
    private const int PageSize = 25;

    public static void MapReviews(this RouteGroupBuilder api)
    {
        api.MapGet("/reviews", async (GanderDb db, int? repositoryId, string? status, string? risk, string? search, int? page) =>
        {
            var query = db.Reviews.AsNoTracking();
            if (repositoryId is not null) query = query.Where(r => r.RepositoryId == repositoryId);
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

        api.MapGet("/reviews/{id:int}", async (int id, GanderDb db) =>
        {
            var r = await db.Reviews.AsNoTracking().Include(x => x.Prompt).Include(x => x.Findings).SingleOrDefaultAsync(x => x.Id == id)
                ?? throw UserFacingException.NotFound("Review");
            var samePull = await db.Reviews.AsNoTracking().Where(x => x.RepositoryId == r.RepositoryId && x.PrNumber == r.PrNumber)
                .OrderByDescending(x => x.Id).Take(50).Select(ListItem).ToListAsync();
            var item = samePull.SingleOrDefault(x => x.Id == id) ?? await db.Reviews.Where(x => x.Id == id).Select(ListItem).SingleAsync();
            return new ReviewDetail(item, r.Summary, r.Error, r.Additions, r.Deletions, r.FilesReviewed, r.FilesSkipped, SkippedFile.Parse(r.SkippedFiles),
                r.PromptId, r.Prompt?.Name, r.PromptVersion, r.ProviderKind, r.InputTokens, r.OutputTokens, r.Attempts, r.NextAttemptAt,
                r.Findings.OrderByDescending(f => f.Severity).ThenBy(f => f.Path).ThenBy(f => f.Line).Select(f => new FindingDto(
                    f.Id, f.Path, f.StartLine, f.Line, f.Severity, f.Category, f.Title, f.Body, f.Suggestion,
                    f.GitHubCommentId is { } c ? $"{r.PrUrl}#discussion_r{c}" : null, f.ThumbsUp, f.ThumbsDown)).ToList(),
                samePull.Where(x => x.Id != id).ToList());
        });

        api.MapPost("/reviews", async (StartReviewRequest req, GanderDb db, GitHubClient github, ReviewQueue queue, CancellationToken ct) =>
        {
            var repo = await db.Repositories.Include(r => r.Installation).SingleOrDefaultAsync(r => r.Id == req.RepositoryId, ct)
                ?? throw UserFacingException.NotFound("Repository");
            if (req.PromptId is { } p && !await db.Prompts.AnyAsync(x => x.Id == p, ct)) throw UserFacingException.NotFound("Prompt");
            if (!await db.Providers.AnyAsync(ct)) throw new UserFacingException("Add an AI provider before running reviews.");

            GhPull pull;
            try { pull = await github.GetPullAsync(repo, req.PrNumber, ct); }
            catch (GitHubException e) when (e.Status == System.Net.HttpStatusCode.NotFound)
            {
                throw UserFacingException.NotFound($"Pull request #{req.PrNumber}");
            }
            catch (GitHubException e) { throw new UserFacingException(e.Message, 502); }

            var review = await queue.EnqueueRequestedAsync(repo, pull, ReviewTrigger.Manual, req.DryRun, req.PromptId, ct);
            return new { review.Id };
        });

        api.MapGet("/settings", async (GanderDb db) =>
        {
            var s = await db.Settings.AsNoTracking().SingleAsync();
            return new SettingsDto(s.PublicUrl, s.PollingEnabled, s.PollIntervalMinutes);
        });

        // The public URL is fixed when the GitHub App is created, so it is not editable here.
        api.MapPut("/settings", async (SettingsDto req, GanderDb db) =>
        {
            if (req.PollIntervalMinutes is < 1 or > 1440) throw new UserFacingException("Check every 1 to 1440 minutes.");
            await db.Settings.ExecuteUpdateAsync(s => s.SetProperty(x => x.PollingEnabled, req.PollingEnabled)
                .SetProperty(x => x.PollIntervalMinutes, req.PollIntervalMinutes));
            return Results.NoContent();
        });
    }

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
