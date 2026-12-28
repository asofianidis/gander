using System.Net.Http.Json;
using System.Text.Json;
using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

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
        Assert.Equal("Checks: Read and write", status.GetProperty("apps")[0].GetProperty("installations")[0].GetProperty("missingAccess").GetString());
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

    private static async Task SendAsync(GanderFactory app, string name, object payload)
    {
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook(name, payload))).EnsureSuccessStatusCode();
        await FinishedAsync(app);
    }

    private static Task PushAsync(GanderFactory app, string sha, string type = "User", string association = "MEMBER")
    {
        app.GitHub.AddPull(1, sha, type: type, association: association);
        return SendAsync(app, "pull_request", new { action = "synchronize", repository = app.GitHub.Repositories[0], pull_request = app.GitHub.Pulls[1] });
    }

    private static Task SayAsync(GanderFactory app, string body, string association = "MEMBER", string type = "User") => SendAsync(app, "issue_comment", new
    {
        action = "created", repository = app.GitHub.Repositories[0], issue = new { number = 1, pull_request = new { } },
        comment = new GhIssueComment(9, body, association, new GhAccount("dev", type, null)),
    });

    [Theory]
    [InlineData(null, "neutral")]
    [InlineData(Severity.Critical, "failure")]
    public async Task A_paused_pull_request_waits_until_it_is_resumed(Severity? blockOn, string whilePaused)
    {
        await using var app = new GanderFactory();
        await ReviewAsync(app, blockOn);
        await SayAsync(app, "/gander pause", "NONE");
        await SayAsync(app, "/gander pause");
        Assert.Equal("+1", Assert.Single(app.GitHub.Reactions));
        await PushAsync(app, "sha2");
        Assert.Single(app.Ai.Requests);
        Assert.Equal(("sha2", whilePaused), app.GitHub.Checks.Select(c => (c.Sha, c.Conclusion)).Last());

        await SayAsync(app, "/Gander resume please");
        Assert.Equal(2, app.Ai.Requests.Count);
        Assert.Equal(("sha2", "success"), app.GitHub.Checks.Select(c => (c.Sha, c.Conclusion)).Last());
        await SayAsync(app, "/gander resume"); // Nothing was missed this time.
        Assert.Equal(2, app.Ai.Requests.Count);
        await PushAsync(app, "sha3");
        Assert.Equal(3, app.Ai.Requests.Count);
    }

    [Fact]
    public async Task A_paused_pull_request_can_still_be_reviewed_on_request()
    {
        await using var app = new GanderFactory();
        await ReviewAsync(app);
        await SayAsync(app, "/gander pause");
        await SayAsync(app, "/gander review");
        Assert.Equal(2, app.Ai.Requests.Count);
    }

    [Theory]
    [InlineData("/gander", "MEMBER", "User", true)]
    [InlineData("/gander help", "MEMBER", "User", true)]
    [InlineData("/gander reveiw", "MEMBER", "User", true)]
    [InlineData("/gander help", "NONE", "User", false)]
    [InlineData("/gander help", "MEMBER", "Bot", false)]
    [InlineData("/ganders help", "MEMBER", "User", false)]
    [InlineData("Try /gander help", "MEMBER", "User", false)]
    public async Task Help_answers_collaborators_only(string body, string association, string type, bool answered)
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        await SayAsync(app, body, association, type);
        Assert.Equal(answered ? 1 : 0, app.GitHub.Conversation.Count(c => c.Contains("`/gander resume`")));
        Assert.Equal(body.EndsWith("reveiw"), app.GitHub.Conversation.Any(c => c.StartsWith("Gander does not know")));
        Assert.Empty(app.Ai.Requests);
    }

    [Theory]
    [InlineData("Bot", "MEMBER", "Pull requests from bots are not reviewed")]
    [InlineData("User", "NONE", "Pull requests from outside contributors are not reviewed")]
    public async Task Pull_requests_that_are_left_out_do_not_wait_for_a_check(string type, string association, string title)
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync(r => (r.BlockOn, r.CollaboratorsOnly) = (Severity.Major, true));
        await PushAsync(app, "sha1", type, association);
        await PushAsync(app, "sha1", type, association);
        Assert.Equal(("sha1", "neutral", title), Assert.Single(app.GitHub.Checks));
        Assert.Empty(app.Ai.Requests);
    }

    [Fact]
    public async Task Commits_that_are_not_reviewed_keep_what_was_found_before()
    {
        await using var app = new GanderFactory();
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2));
        var admin = await ReviewAsync(app, Severity.Major);
        await app.WithDbAsync(db => db.Repositories.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReviewOnPush, false)));
        await PushAsync(app, "sha2");
        Assert.Equal(("sha2", "failure", "1 finding to fix or dismiss before merging"), app.GitHub.Checks.Last());

        (await admin.PutAsJsonAsync("/api/findings/1/state", new { state = "dismissed" })).EnsureSuccessStatusCode();
        Assert.Equal(("sha2", "neutral"), (app.GitHub.Checks.Last().Sha, app.GitHub.Checks.Last().Conclusion));
        Assert.Equal("success", app.GitHub.Checks[0].Conclusion);
    }

    [Theory]
    [InlineData("check_run")]
    [InlineData("check_suite")]
    public async Task Running_the_check_again_asks_for_a_review(string kind)
    {
        await using var app = new GanderFactory();
        await ReviewAsync(app);
        var check = new { head_sha = "sha1", external_id = kind == "check_run" ? "1" : null, pull_requests = Array.Empty<object>() };
        await SendAsync(app, kind, kind == "check_run"
            ? new { action = "rerequested", repository = app.GitHub.Repositories[0], check_run = check }
            : new { action = "rerequested", repository = app.GitHub.Repositories[0], check_suite = check });
        Assert.Equal(2, (await app.DrainAsync()).Count);
    }

    [Fact]
    public async Task Merge_queues_are_let_through()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        await SendAsync(app, "merge_group", new { action = "checks_requested", repository = app.GitHub.Repositories[0], merge_group = new { head_sha = "queued" } });
        Assert.Equal(("queued", "success"), Assert.Single(app.GitHub.Checks.Select(c => (c.Sha, c.Conclusion))));
    }

    [Fact]
    public async Task A_result_GitHub_missed_is_reported_later()
    {
        await using var app = new GanderFactory();
        app.GitHub.ChecksDown = true;
        await ReviewAsync(app);
        for (var i = 0; i < 100 && !await app.WithDbAsync(db => db.Reviews.AnyAsync(r => r.CheckPending)); i++) await Task.Delay(50);
        app.GitHub.ChecksDown = false;
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CheckRuns>().FinishPendingAsync(CancellationToken.None);
        Assert.Equal(("sha1", "success"), Assert.Single(app.GitHub.Checks.Select(c => (c.Sha, c.Conclusion))));
        Assert.False(await app.WithDbAsync(db => db.Reviews.AnyAsync(r => r.CheckPending)));
    }
}
