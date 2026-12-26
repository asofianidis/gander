using System.Net.Http.Json;
using Gander.Api.Analytics;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Gander.Tests;

public class AnalyticsTests
{
    private static Review Make(int daysAgo, ReviewStatus status = ReviewStatus.Completed, bool dryRun = false, double? cost = 1, int pr = 1, params Severity[] findings)
    {
        var at = DateTime.UtcNow.AddDays(-daysAgo);
        return new Review
        {
            RepositoryId = 1, PrNumber = pr, PrTitle = "t", PrAuthor = "a", PrUrl = "u", HeadSha = Guid.NewGuid().ToString(), Status = status,
            DryRun = dryRun, Risk = RiskLevel.High, Model = "m", PromptId = 1, PromptVersion = 1, QueuedAt = at, StartedAt = at, CompletedAt = at.AddSeconds(30),
            InputTokens = 10, OutputTokens = 5, CostUsd = cost,
            Findings = findings.Select(s => new Finding { Path = "p", Title = "t", Body = "b", Severity = s, Category = FindingCategory.Bug, ThumbsUp = 1 }).ToList(),
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pull_requests_merged_with_serious_findings_are_listed(bool webhook)
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        await app.WithDbAsync(db =>
        {
            db.Reviews.AddRange(Make(3, pr: 1, findings: [Severity.Critical, Severity.Minor]), Make(2, pr: 1, findings: [Severity.Major]),
                Make(1, pr: 2, findings: [Severity.Major]), Make(1, pr: 3, findings: [Severity.Minor]), Make(1, pr: 4, findings: [Severity.Major]), Make(1, pr: 5, findings: [Severity.Major]));
            return db.SaveChangesAsync();
        });
        // 1 and 3 are merged, 2 was closed without merging, 4 is open and 5 is gone.
        foreach (var number in new[] { 1, 2, 3 })
            app.GitHub.Pulls[number] = app.GitHub.AddPull(number) with { State = "closed", MergedAt = number == 2 ? null : DateTime.UtcNow };
        app.GitHub.AddPull(4);
        await UpdateAsync("closed", 1, 2, 3);

        var merged = Assert.Single(await MergedAsync());
        Assert.Equal((2, "acme/widgets", 1, 1, 1), (merged.ReviewId, merged.Repository, merged.PrNumber, merged.Critical, merged.Major));

        app.GitHub.AddPull(1);
        await UpdateAsync("reopened", 1);
        Assert.Empty(await MergedAsync());

        async Task<List<MergedPull>> MergedAsync() => (await admin.GetFromJsonAsync<AnalyticsReport>("/api/analytics?days=7", GanderFactory.Json))!.MergedWithFindings;

        async Task UpdateAsync(string action, params int[] numbers)
        {
            if (webhook)
                foreach (var number in numbers)
                    (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request",
                        new { action, repository = app.GitHub.Repositories[0], pull_request = app.GitHub.Pulls[number] }))).EnsureSuccessStatusCode();
            else
            {
                await using var scope = app.Services.CreateAsyncScope();
                await app.Services.GetRequiredService<PullRequestPoller>().PollAsync(scope.ServiceProvider, default);
            }
        }
    }

    [Fact]
    public async Task Report_separates_periods_dry_runs_and_failures()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        await app.ConnectGitHubAsync(admin);
        await app.WithDbAsync(db =>
        {
            db.Reviews.AddRange(
                Make(0, findings: [Severity.Critical, Severity.Nit]),
                Make(1, pr: 2, cost: null),
                Make(1, ReviewStatus.Failed, cost: 0.5),
                Make(2, dryRun: true, findings: [Severity.Major]),
                Make(8, findings: [Severity.Minor]));
            return db.SaveChangesAsync();
        });

        var report = (await admin.GetFromJsonAsync<AnalyticsReport>("/api/analytics?days=7", GanderFactory.Json))!;

        Assert.Equal((2, 2, 2, 1), (report.Current.Reviews, report.Current.PullRequests, report.Current.Findings, report.Current.Failed));
        Assert.Equal(2.5, report.Current.CostUsd, 6); // Dry runs and failures cost money too.
        Assert.Equal(1, report.Current.UnpricedReviews);
        Assert.Equal(30, report.Current.AverageSeconds!.Value, 3);
        Assert.Equal(2, report.Current.ThumbsUp);
        Assert.Equal(1, report.Previous.Reviews);
        Assert.Equal(7, report.Daily.Count);
        Assert.Equal((1, 1, 0, 1), (report.Daily[^1].Reviews, report.Daily[^1].Critical, report.Daily[^1].Major, report.Daily[^1].Nit));
        Assert.Equal(2, report.Risk.High);
        Assert.Equal(1, Assert.Single(report.Models).FindingsPerReview);
        Assert.Equal("General review", Assert.Single(report.Prompts).Name);

        Assert.Equal(1, report.Models[0].CostUsd);

        await app.WithDbAsync(db => db.Reviews.ExecuteUpdateAsync(x => x.SetProperty(r => r.CostUsd, (double?)null)));
        report = (await admin.GetFromJsonAsync<AnalyticsReport>("/api/analytics?days=7", GanderFactory.Json))!;
        Assert.Null(report.Models[0].CostUsd); // Unknown, not free.

        var other = (await admin.GetFromJsonAsync<AnalyticsReport>("/api/analytics?repositoryId=99", GanderFactory.Json))!;
        Assert.Equal(0, other.Current.Reviews);
        Assert.Null(other.Current.AverageSeconds);
    }

    [Fact]
    public async Task Reactions_are_read_from_github()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        var review = Make(0, findings: [Severity.Major]);
        review.Findings[0].GitHubCommentId = 77;
        await app.WithDbAsync(db => { db.Reviews.Add(review); return db.SaveChangesAsync(); });
        app.GitHub.Comments.Enqueue(new GhPostedComment(77, "x", new GhReactions(3, 2)));

        await app.Services.GetServices<IHostedService>().OfType<FeedbackSync>().Single().SyncAsync(default);

        var finding = await app.WithDbAsync(db => db.Findings.SingleAsync());
        Assert.Equal((3, 2), (finding.ThumbsUp, finding.ThumbsDown));
    }
}
