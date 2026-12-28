using Gander.Api.Auth;
using Gander.Api.Data;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Analytics;

public record Totals(
    int Reviews, int PullRequests, int Findings, int Failed, double? AverageSeconds, double CostUsd, int UnpricedReviews,
    long InputTokens, long OutputTokens, int ThumbsUp, int ThumbsDown, int Fixed);
public record DayPoint(DateOnly Date, int Reviews, int Critical, int Major, int Minor, int Nit, double CostUsd);
public record CategoryCount(FindingCategory Category, int Count);
public record RiskCounts(int Low, int Medium, int High);
public record RepositoryStats(int Id, string Name, int Reviews, int PullRequests, int Findings, double? CostUsd);
public record ModelStats(string Model, int Reviews, double FindingsPerReview, double? AverageSeconds, double? CostUsd, int ThumbsUp, int ThumbsDown, int Findings, int Fixed);
public record PromptStats(int? PromptId, string Name, int? Version, int Reviews, double FindingsPerReview, int ThumbsUp, int ThumbsDown, int Findings, int Fixed);
/// <param name="ReviewId">The latest review with one of them, whose page lists the others too.</param>
public record MergedPull(int ReviewId, string Repository, int PrNumber, string Title, DateTime MergedAt, int Critical, int Major);
public record AnalyticsReport(
    Totals Current, Totals Previous, List<DayPoint> Daily, List<CategoryCount> Categories, RiskCounts Risk,
    List<RepositoryStats> Repositories, List<ModelStats> Models, List<PromptStats> Prompts, List<MergedPull> MergedWithFindings);

public static class AnalyticsEndpoints
{
    public static void MapAnalytics(this RouteGroupBuilder api) =>
        api.MapGet("/analytics", async (Access access, GanderDb db, int? days, int? repositoryId, string? owner, CancellationToken ct) =>
        {
            var length = Math.Clamp(days ?? 30, 1, 365);
            // Whole UTC days, ending today, compared with the same number of days before that.
            var from = DateTime.UtcNow.Date.AddDays(1 - length);
            var previousFrom = from.AddDays(-length);

            var repositories = access.Repositories.OwnedBy(owner).Where(r => repositoryId == null || r.Id == repositoryId);
            var reviews = db.Reviews.AsNoTracking().Where(r => r.QueuedAt >= previousFrom && repositories.Any(x => x.Id == r.RepositoryId));
            var rows = await reviews.Select(r => new Row(
                r.Id, r.RepositoryId, r.Repository.FullName, r.PrNumber, r.Status, r.DryRun, r.Risk, r.Model, r.PromptId,
                r.Prompt!.Name, r.PromptVersion, r.QueuedAt, r.StartedAt, r.CompletedAt, r.InputTokens, r.OutputTokens, r.CostUsd)).ToListAsync(ct);
            var findings = (await reviews.Where(r => r.Status == ReviewStatus.Completed && !r.DryRun).SelectMany(r => r.Findings)
                .Select(f => new FindingRow(f.ReviewId, f.Severity, f.Category, f.ThumbsUp, f.ThumbsDown, f.State)).ToListAsync(ct)).ToLookup(f => f.ReviewId);

            var merged = await (
                from p in db.PullStates.AsNoTracking()
                where p.MergedAt >= @from && repositories.Any(r => r.Id == p.RepositoryId)
                from f in db.Findings.Serious()
                where f.Review.RepositoryId == p.RepositoryId && f.Review.PrNumber == p.PrNumber
                select new { p.Id, p.Repository.FullName, p.PrNumber, p.MergedAt, f.ReviewId, f.Review.PrTitle, f.Severity }).ToListAsync(ct);

            var current = rows.Where(r => r.QueuedAt >= from).ToList();
            var done = current.Where(r => r.Counts).ToList();
            var byDay = current.ToLookup(r => DateOnly.FromDateTime(r.QueuedAt));

            return new AnalyticsReport(
                Summarize(current, findings),
                Summarize(rows.Where(r => r.QueuedAt < from).ToList(), findings),
                Enumerable.Range(0, length).Select(i => DateOnly.FromDateTime(from.AddDays(i))).Select(day =>
                {
                    var counted = byDay[day].Where(r => r.Counts).ToList();
                    var found = counted.SelectMany(r => findings[r.Id]).ToLookup(f => f.Severity);
                    return new DayPoint(day, counted.Count, found[Severity.Critical].Count(), found[Severity.Major].Count(),
                        found[Severity.Minor].Count(), found[Severity.Nit].Count(), byDay[day].Sum(r => r.CostUsd ?? 0));
                }).ToList(),
                done.SelectMany(r => findings[r.Id]).GroupBy(f => f.Category).Select(g => new CategoryCount(g.Key, g.Count()))
                    .OrderByDescending(c => c.Count).ToList(),
                new RiskCounts(done.Count(r => r.Risk == RiskLevel.Low), done.Count(r => r.Risk == RiskLevel.Medium), done.Count(r => r.Risk == RiskLevel.High)),
                done.GroupBy(r => (r.RepositoryId, r.Repository)).Select(g => new RepositoryStats(g.Key.RepositoryId, g.Key.Repository, g.Count(),
                    g.Select(r => r.PrNumber).Distinct().Count(), g.Sum(r => findings[r.Id].Count()), Cost(g)))
                    .OrderByDescending(r => r.Reviews).ToList(),
                done.Where(r => r.Model != null).GroupBy(r => r.Model!).Select(g => new ModelStats(g.Key, g.Count(), PerReview(g), AverageSeconds(g),
                    Cost(g), Up(g), Down(g), Found(g), Fixed(g))).OrderByDescending(m => m.Reviews).ToList(),
                done.GroupBy(r => (r.PromptId, r.PromptName, r.PromptVersion)).Select(g => new PromptStats(g.Key.PromptId,
                    g.Key.PromptName ?? "Deleted prompt", g.Key.PromptId is null ? null : g.Key.PromptVersion, g.Count(), PerReview(g), Up(g), Down(g), Found(g), Fixed(g)))
                    .OrderByDescending(p => p.Reviews).ToList(),
                merged.GroupBy(m => m.Id).Select(g => (Latest: g.MaxBy(m => m.ReviewId)!, All: g)).Select(g => new MergedPull(g.Latest.ReviewId, g.Latest.FullName,
                    g.Latest.PrNumber, g.Latest.PrTitle, g.Latest.MergedAt!.Value, g.All.Count(m => m.Severity == Severity.Critical), g.All.Count(m => m.Severity == Severity.Major)))
                    .OrderByDescending(m => m.MergedAt).Take(20).ToList());

            double PerReview(IEnumerable<Row> g) => g.Average(r => (double)findings[r.Id].Count());
            int Found(IEnumerable<Row> g) => g.Sum(r => findings[r.Id].Count());
            int Fixed(IEnumerable<Row> g) => g.Sum(r => findings[r.Id].Count(f => f.State == FindingState.Fixed));
            int Up(IEnumerable<Row> g) => g.Sum(r => findings[r.Id].Sum(f => f.ThumbsUp));
            int Down(IEnumerable<Row> g) => g.Sum(r => findings[r.Id].Sum(f => f.ThumbsDown));
        });

    private static Totals Summarize(List<Row> rows, ILookup<int, FindingRow> findings)
    {
        var done = rows.Where(r => r.Counts).ToList();
        var found = done.SelectMany(r => findings[r.Id]).ToList();
        return new Totals(
            done.Count, done.Select(r => (r.RepositoryId, r.PrNumber)).Distinct().Count(), found.Count,
            rows.Count(r => r.Status == ReviewStatus.Failed && !r.DryRun), AverageSeconds(done),
            // Spend covers everything that called a model, including dry runs and failures.
            rows.Sum(r => r.CostUsd ?? 0), rows.Count(r => r.InputTokens > 0 && r.CostUsd is null),
            rows.Sum(r => r.InputTokens), rows.Sum(r => r.OutputTokens), found.Sum(f => f.ThumbsUp), found.Sum(f => f.ThumbsDown),
            found.Count(f => f.State == FindingState.Fixed));
    }

    /// <summary>Null when nothing in the group has a known cost, which is not the same as free.</summary>
    private static double? Cost(IEnumerable<Row> rows) => rows.Aggregate((double?)null, (sum, r) => r.CostUsd is { } cost ? (sum ?? 0) + cost : sum);

    private static double? AverageSeconds(IEnumerable<Row> rows) => rows.Average(r => (r.CompletedAt - r.StartedAt)?.TotalSeconds);

    private record Row(
        int Id, int RepositoryId, string Repository, int PrNumber, ReviewStatus Status, bool DryRun, RiskLevel? Risk, string? Model, int? PromptId,
        string? PromptName, int? PromptVersion, DateTime QueuedAt, DateTime? StartedAt, DateTime? CompletedAt, long InputTokens, long OutputTokens, double? CostUsd)
    {
        /// <summary>Dry runs and unfinished reviews say nothing about how reviews are going.</summary>
        public bool Counts => Status == ReviewStatus.Completed && !DryRun;
    }

    private record FindingRow(int ReviewId, Severity Severity, FindingCategory Category, int ThumbsUp, int ThumbsDown, FindingState State);
}
