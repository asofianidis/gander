using System.Net;
using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Reviews;

namespace Gander.Tests;

public class ReliabilityTests
{
    private const string Patch = "@@ -1,1 +1,2 @@\n a\n+b";
    // Two of these do not fit in one model call.
    private static readonly string BigPatch = "@@ -1,1 +1,2 @@\n a\n+" + new string('x', 150_000);

    private static async Task<GanderFactory> ReadyAsync(Action<Repository>? configure = null, params GhFile[] files)
    {
        var app = new GanderFactory();
        await app.CreateReadyAsync(configure);
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = files.Length > 0 ? [.. files] : [new GhFile("src/app.cs", "modified", 1, 0, Patch, null)];
        return app;
    }

    private static async Task SendAsync(GanderFactory app, string action = "opened") =>
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request",
            new { action, repository = app.GitHub.Repositories[0], pull_request = app.GitHub.Pulls[1] }))).EnsureSuccessStatusCode();

    [Fact]
    public async Task Temporary_failures_are_retried_without_paying_for_finished_parts_again()
    {
        await using var app = await ReadyAsync(null, new GhFile("a.cs", "added", 1, 0, BigPatch, null), new GhFile("b.cs", "added", 1, 0, BigPatch, null));
        var failures = 2;
        app.Ai.Reply = r => r.User.Contains("path=\"b.cs\"") && failures-- > 0
            ? throw new AiException("Rate limited.", transient: true)
            : Task.FromResult(FakeAi.Clean);
        await SendAsync(app);

        var review = Assert.Single(await app.DrainAsync());
        Assert.Equal((ReviewStatus.Completed, 3, 2), (review.Status, review.Attempts, review.FilesReviewed));
        Assert.Null(review.Error);
        Assert.Null(review.Checkpoint);
        Assert.Single(app.Ai.Requests, r => r.User.Contains("path=\"a.cs\""));
        Assert.Equal(12, review.CostUsd!.Value, 6); // Two answered calls at $6 each.
        Assert.Single(app.GitHub.Reviews);
        Assert.Empty(app.GitHub.Conversation);
    }

    [Fact]
    public async Task Lasting_failures_are_reported_once_on_the_pull_request()
    {
        await using var app = await ReadyAsync(r => r.ReviewOnPush = false);
        app.Ai.Reply = _ => throw new AiException("Account 1234 is out of quota.", transient: true);
        await SendAsync(app);
        Assert.Equal((ReviewStatus.Failed, 4), Assert.Single((await app.DrainAsync()).Select(r => (r.Status, r.Attempts))));

        // The pull request never got its first review, so a push still counts even with reviews on push turned off.
        app.GitHub.AddPull(1, "sha2");
        await SendAsync(app, "synchronize");
        Assert.Equal(2, (await app.DrainAsync()).Count);

        var notice = Assert.Single(app.GitHub.Conversation);
        Assert.Contains("nothing here has been checked", notice);
        Assert.DoesNotContain("1234", notice);
    }

    [Fact]
    public async Task A_part_that_fails_does_not_lose_the_others()
    {
        await using var app = await ReadyAsync(null, new GhFile("a.cs", "added", 1, 0, BigPatch, null), new GhFile("b.cs", "added", 1, 0, BigPatch, null));
        app.Ai.Reply = r => r.User.Contains("path=\"b.cs\"") ? throw new AiException("Declined.") : Task.FromResult(FakeAi.WithFinding(2, path: "a.cs"));
        await SendAsync(app);
        Assert.Equal(ReviewStatus.Completed, Assert.Single(await app.DrainAsync()).Status);
        var body = Assert.Single(app.GitHub.Reviews).Body;
        Assert.Contains("**Not reviewed:** 1 file\n- `b.cs` (the model did not answer)", body);
    }

    [Fact]
    public async Task Nothing_reviewed_is_not_called_low_risk()
    {
        await using var app = await ReadyAsync(null, new GhFile("huge.sql", "modified", 90_000, 0, null, null), new GhFile("logo.png", "added", 0, 0, null, null));
        await SendAsync(app);
        var review = Assert.Single(await app.DrainAsync());
        Assert.Null(review.Risk);
        Assert.Equal([new(SkipReason.TooLarge, "huge.sql"), new(SkipReason.NoText, "logo.png")], SkippedFile.Parse(review.SkippedFiles));
        var body = Assert.Single(app.GitHub.Reviews).Body;
        Assert.DoesNotContain("Risk", body);
        Assert.Contains("None of the changed files could be reviewed.", body);
        Assert.Contains("`huge.sql` (too large)", body);
    }

    [Fact]
    public async Task A_review_that_was_posted_before_the_connection_dropped_is_not_posted_twice()
    {
        await using var app = await ReadyAsync();
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2));
        app.GitHub.OnReviewStored = () => throw new HttpRequestException("Connection reset");
        await SendAsync(app);
        var review = Assert.Single(await app.DrainAsync());
        Assert.Equal((ReviewStatus.Completed, 2, 501), (review.Status, review.Attempts, review.GitHubReviewId));
        Assert.NotNull(Assert.Single(review.Findings).GitHubCommentId);
        Assert.Single(app.GitHub.Reviews);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "x", true)]
    [InlineData(HttpStatusCode.Forbidden, "API rate limit exceeded", true)]
    [InlineData(HttpStatusCode.Forbidden, "Resource not accessible", false)]
    [InlineData(HttpStatusCode.NotFound, "x", false)]
    public void GitHub_errors_worth_retrying(HttpStatusCode status, string message, bool expected) =>
        Assert.Equal(expected, new GitHubException(status, message).Transient);
}
