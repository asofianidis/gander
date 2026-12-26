using System.Net.Http.Json;
using System.Text.Json;
using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Microsoft.EntityFrameworkCore;

namespace Gander.Tests;

public class CheckRunTests
{
    private static async Task<HttpClient> ReviewAsync(GanderFactory app, Severity? blockOn = null)
    {
        var admin = await app.CreateReadyAsync(r => r.BlockOn = blockOn);
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [new GhFile("src/app.cs", "added", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null)];
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request",
            new { action = "opened", repository = app.GitHub.Repositories[0], pull_request = app.GitHub.Pulls[1] }))).EnsureSuccessStatusCode();
        await FinishedAsync(app);
        return admin;
    }

    /// <summary>The check is updated just after the review itself is saved.</summary>
    private static async Task FinishedAsync(GanderFactory app)
    {
        await app.DrainAsync();
        for (var i = 0; i < 100 && app.GitHub.Checks.Any(c => c.Conclusion is null); i++) await Task.Delay(20);
    }

    [Theory]
    [InlineData(null, "major", "neutral")]
    [InlineData(Severity.Critical, "major", "neutral")]
    [InlineData(Severity.Major, "major", "failure")]
    [InlineData(Severity.Major, null, "success")]
    public async Task Findings_decide_the_conclusion(Severity? blockOn, string? found, string expected)
    {
        await using var app = new GanderFactory();
        if (found is not null) app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2, found));
        await ReviewAsync(app, blockOn);
        Assert.Equal(("sha1", expected), Assert.Single(app.GitHub.Checks.Select(c => (c.Sha, c.Conclusion))));
    }

    [Fact]
    public async Task Dismissing_the_last_blocking_finding_unblocks()
    {
        await using var app = new GanderFactory();
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2));
        var admin = await ReviewAsync(app, Severity.Major);
        Assert.Equal("1 finding to fix or dismiss before merging", Assert.Single(app.GitHub.Checks).Title);
        (await admin.PutAsJsonAsync("/api/findings/1/state", new { state = "dismissed" })).EnsureSuccessStatusCode();
        Assert.Equal("success", Assert.Single(app.GitHub.Checks).Conclusion);
    }

    [Theory]
    [InlineData(null, "neutral")]
    [InlineData(Severity.Critical, "failure")]
    public async Task A_failed_review_only_passes_when_nothing_blocks(Severity? blockOn, string expected)
    {
        await using var app = new GanderFactory();
        app.Ai.Reply = _ => throw new AiException("No.");
        await ReviewAsync(app, blockOn);
        Assert.Equal(expected, Assert.Single(app.GitHub.Checks).Conclusion);
    }

    [Fact]
    public async Task Without_permission_reviews_still_work_and_the_app_says_what_is_missing()
    {
        await using var app = new GanderFactory();
        app.GitHub.Permissions["checks"] = "read";
        var admin = await ReviewAsync(app);
        Assert.Empty(app.GitHub.Checks);
        Assert.Single(app.GitHub.Reviews);
        var status = await admin.GetFromJsonAsync<JsonElement>("/api/github");
        Assert.Equal("Checks: Read and write", status.GetProperty("installations")[0].GetProperty("missingAccess").GetString());
    }

    [Fact]
    public async Task Cancelling_between_attempts_ends_the_check()
    {
        await using var app = new GanderFactory { Settings = new() { ["RetryDelaySeconds"] = "3600" } };
        var admin = await app.CreateReadyAsync();
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [new GhFile("src/app.cs", "added", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null)];
        app.Ai.Reply = _ => throw new AiException("Busy.", transient: true);
        (await admin.PostAsJsonAsync("/api/reviews", new { repositoryId = 1, prNumber = 1, dryRun = false })).EnsureSuccessStatusCode();
        for (var i = 0; i < 100 && !await app.WithDbAsync(db => db.Reviews.AnyAsync(r => r.NextAttemptAt != null)); i++) await Task.Delay(50);
        Assert.Null(Assert.Single(app.GitHub.Checks).Conclusion);
        (await admin.PostAsync("/api/reviews/1/cancel", null)).EnsureSuccessStatusCode();
        Assert.Equal("cancelled", Assert.Single(app.GitHub.Checks).Conclusion);
    }
}
