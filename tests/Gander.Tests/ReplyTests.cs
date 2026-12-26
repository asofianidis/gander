using System.Net.Http.Json;
using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;

namespace Gander.Tests;

public class ReplyTests
{
    /// <summary>Opens a pull request with one major finding, whose comment has id 1000.</summary>
    private static async Task<GanderFactory> WithFindingAsync(Action<Repository>? configure = null)
    {
        var app = new GanderFactory();
        await app.CreateReadyAsync(configure);
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [new GhFile("src/app.cs", "added", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null)];
        app.GitHub.Contents["src/app.cs"] = "a\nb";
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2));
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request",
            new { action = "opened", repository = app.GitHub.Repositories[0], pull_request = app.GitHub.Pulls[1] }))).EnsureSuccessStatusCode();
        await app.DrainAsync();
        app.Ai.Requests.Clear();
        return app;
    }

    private static async Task SayAsync(GanderFactory app, long id, string body, string author = "dev", string association = "MEMBER", string type = "User")
    {
        var user = new GhAccount(author, type, null);
        app.GitHub.Comments.Enqueue(new GhPostedComment(id, body, null, 1000, user));
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request_review_comment", new
        {
            action = "created",
            repository = app.GitHub.Repositories[0],
            pull_request = new { number = 1 },
            comment = new GhIssueComment(id, body, association, user, 1000),
        }))).EnsureSuccessStatusCode();
        for (var i = 0; i < 100 && await app.WithDbAsync(db => db.ThreadReplies.AnyAsync(r => !r.Done)); i++) await Task.Delay(20);
    }

    private static Task<Finding> FindingAsync(GanderFactory app) => app.WithDbAsync(db => db.Findings.Include(f => f.Review).SingleAsync());
    private static string[] Answers(GanderFactory app) => app.GitHub.Comments.Where(c => c.Body.Contains("gander:reply")).Select(c => c.Body).ToArray();

    [Fact]
    public async Task A_good_reason_withdraws_the_finding()
    {
        await using var app = await WithFindingAsync(r => r.BlockOn = Severity.Major);
        app.Ai.Reply = _ => Task.FromResult("""{"reply":"Fair, @dev checks this upstream.","verdict":"withdraw"}""");
        await SayAsync(app, 2000, "This is intentional.");

        Assert.Contains("@\u200bdev checks this", Assert.Single(Answers(app)));
        var user = Assert.Single(app.Ai.Requests).User;
        Assert.Contains("dev: This is intentional.", user);
        Assert.Contains("    2 b", user);
        var finding = await FindingAsync(app);
        Assert.Equal(FindingState.Dismissed, finding.State);
        Assert.Equal(12, finding.Review.CostUsd!.Value, 6); // The review and the answer, $6 each.
        Assert.Equal("success", app.GitHub.Checks.Single().Conclusion);
    }

    [Fact]
    public async Task A_question_is_answered_and_the_finding_stays()
    {
        await using var app = await WithFindingAsync();
        app.Ai.Reply = _ => Task.FromResult("""{"reply":"Because it can be null.","verdict":"keep"}""");
        await SayAsync(app, 2000, "Why?");
        await SayAsync(app, 6000, "Are you sure?");
        Assert.Equal(2, Answers(app).Length);
        Assert.Contains("You: Because it can be null.", app.Ai.Requests.Last().User);
        Assert.Equal(FindingState.Open, (await FindingAsync(app)).State);
    }

    [Fact]
    public async Task Stays_out_of_conversations_between_people_unless_asked()
    {
        await using var app = await WithFindingAsync();
        app.Ai.Reply = _ => Task.FromResult("""{"reply":"Yes.","verdict":"keep"}""");
        app.GitHub.Comments.Enqueue(new GhPostedComment(1500, "What do you think, dev?", null, 1000, new GhAccount("lead", "User", null)));
        await SayAsync(app, 2000, "I agree with lead.");
        Assert.Empty(Answers(app));
        await SayAsync(app, 2001, "/gander is that right?");
        Assert.Single(Answers(app));
    }

    [Theory]
    [InlineData("outsider")]
    [InlineData("bot")]
    [InlineData("off")]
    public async Task Some_replies_are_ignored(string scenario)
    {
        await using var app = await WithFindingAsync(r => r.ReplyToComments = scenario != "off");
        await SayAsync(app, 2000, "/gander dismiss", association: scenario == "outsider" ? "NONE" : "MEMBER", type: scenario == "bot" ? "Bot" : "User");
        Assert.Equal(FindingState.Open, (await FindingAsync(app)).State);
        Assert.Empty(app.Ai.Requests);
    }

    [Fact]
    public async Task Dismiss_command_needs_no_model()
    {
        await using var app = await WithFindingAsync();
        await SayAsync(app, 2000, "/gander dismiss");
        Assert.Equal(FindingState.Dismissed, (await FindingAsync(app)).State);
        Assert.Empty(app.Ai.Requests);
        Assert.Empty(Answers(app));
    }

    [Fact]
    public async Task Temporary_failures_are_retried()
    {
        await using var app = await WithFindingAsync();
        var failures = 1;
        app.Ai.Reply = _ => failures-- > 0 ? throw new AiException("Busy.", transient: true) : Task.FromResult("""{"reply":"Yes.","verdict":"keep"}""");
        await SayAsync(app, 2000, "Really?");
        Assert.Single(Answers(app));
        Assert.Null(await app.WithDbAsync(db => db.ThreadReplies.Select(r => r.Error).SingleAsync()));
    }

    [Fact]
    public async Task A_reply_that_failed_is_shown_and_can_be_answered_later()
    {
        await using var app = await WithFindingAsync();
        app.Ai.Reply = _ => throw new AiException("Out of quota.");
        await SayAsync(app, 2000, "Why?");
        Assert.Equal("confused", app.GitHub.Reactions.Last());
        var client = app.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { email = GanderFactory.Email, password = GanderFactory.Password })).EnsureSuccessStatusCode();
        async Task<string?> ErrorAsync() => (await client.GetFromJsonAsync<ReviewDetail>("/api/reviews/1", GanderFactory.Json))!.Findings.Single().ReplyError;
        Assert.Equal("Out of quota.", await ErrorAsync());

        app.Ai.Reply = _ => Task.FromResult("""{"reply":"Because.","verdict":"keep"}""");
        (await client.PostAsync("/api/findings/1/reply", null)).EnsureSuccessStatusCode();
        for (var i = 0; i < 100 && await app.WithDbAsync(db => db.ThreadReplies.AnyAsync(r => !r.Done)); i++) await Task.Delay(20);
        Assert.Single(Answers(app));
        Assert.Null(await ErrorAsync());
    }
}
