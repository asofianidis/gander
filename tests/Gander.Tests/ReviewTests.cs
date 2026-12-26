using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Gander.Tests;

public class ReviewTests
{
    private const string Patch = "@@ -1,3 +1,4 @@\n using X;\n-old();\n+new1();\n+new2();\n end();\n@@ -20,2 +21,2 @@\n-a\n+b\n c";

    private static void AddPull(GanderFactory app, int number = 1, string sha = "sha1", string path = "src/app.cs")
    {
        app.GitHub.AddPull(number, sha);
        app.GitHub.Files[number] = [new GhFile(path, "modified", 3, 1, Patch, null)];
    }

    private static async Task SendAsync(GanderFactory app, int number = 1, string action = "opened") =>
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request",
            new { action, repository = app.GitHub.Repositories[0], pull_request = app.GitHub.Pulls[number] }))).EnsureSuccessStatusCode();

    [Fact]
    public async Task Opened_pull_request_gets_an_inline_review()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        AddPull(app);
        app.GitHub.Contents["src/app.cs"] = "WHOLE FILE";
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(3, start: 2));

        await SendAsync(app);
        var review = Assert.Single(await app.DrainAsync());

        Assert.Equal(ReviewStatus.Completed, review.Status);
        Assert.Equal(RiskLevel.Medium, review.Risk);
        Assert.Equal(4 + 2, review.CostUsd!.Value, 6); // 1M input at $4 and 100K output at $20 per million.
        Assert.NotNull(Assert.Single(review.Findings).GitHubCommentId);

        var posted = Assert.Single(app.GitHub.Reviews);
        Assert.Equal("COMMENT", posted.Event);
        Assert.Equal("sha1", posted.CommitId);
        var comment = Assert.Single(posted.Comments);
        Assert.Equal((2, 3, "RIGHT"), (comment.StartLine, comment.Line, comment.Side));
        Assert.Contains("```suggestion\nfixed();\n```", comment.Body);
        Assert.DoesNotContain("@octocat", comment.Body);

        var request = Assert.Single(app.Ai.Requests);
        Assert.Contains("    2 +new1();", request.User);
        Assert.Contains("WHOLE FILE", request.User);
        Assert.Contains("senior engineer", request.System);
    }

    [Fact]
    public async Task Findings_off_the_diff_go_in_the_summary()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        AddPull(app);
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(500));
        await SendAsync(app);
        await app.DrainAsync();
        var posted = Assert.Single(app.GitHub.Reviews);
        Assert.Empty(posted.Comments);
        Assert.Contains("`src/app.cs:500`", posted.Body);
    }

    [Fact]
    public async Task Review_is_still_posted_when_github_rejects_inline_comments()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        AddPull(app);
        app.GitHub.RejectInlineComments = true;
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2));
        await SendAsync(app);
        Assert.Equal(ReviewStatus.Completed, Assert.Single(await app.DrainAsync()).Status);
        Assert.Contains("Null deref", Assert.Single(app.GitHub.Reviews).Body);
    }

    [Fact]
    public async Task Same_commit_is_reviewed_once_and_pushes_do_not_repeat_findings()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        AddPull(app);
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2));
        await Task.WhenAll(SendAsync(app), SendAsync(app));
        Assert.Single(await app.DrainAsync());

        app.Ai.Reply = _ => Task.FromResult(FakeAi.Clean);
        AddPull(app, sha: "sha2");
        await SendAsync(app, action: "synchronize");
        var reviews = await app.DrainAsync();
        Assert.Equal(ReviewTrigger.Push, reviews[1].Trigger);
        Assert.Equal(ReviewStatus.Completed, reviews[1].Status);
        Assert.Contains("src/app.cs:2 Null deref", app.Ai.Requests.Last().User);
        Assert.Single(app.GitHub.Reviews); // Nothing new, so nothing posted.
    }

    [Fact]
    public async Task A_push_during_a_review_replaces_it()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        AddPull(app);
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        app.Ai.Reply = async _ => { started.TrySetResult(); await release.Task; return FakeAi.WithFinding(2); };
        await SendAsync(app);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        AddPull(app, sha: "sha2");
        await SendAsync(app, action: "synchronize");
        release.SetResult();

        var reviews = await app.DrainAsync();
        Assert.Equal([ReviewStatus.Superseded, ReviewStatus.Completed], reviews.Select(r => r.Status));
        Assert.Equal("sha2", Assert.Single(app.GitHub.Reviews).CommitId);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("bot")]
    [InlineData("outsider")]
    [InlineData("disabled")]
    public async Task Settings_decide_which_pull_requests_are_skipped(string scenario)
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync(r => { r.CollaboratorsOnly = true; r.Enabled = scenario != "disabled"; });
        app.GitHub.AddPull(1, draft: scenario == "draft", type: scenario == "bot" ? "Bot" : "User",
            association: scenario == "outsider" ? "NONE" : "MEMBER");
        await SendAsync(app);
        Assert.Empty(await app.DrainAsync());
    }

    [Fact]
    public async Task Threshold_cap_and_ignored_paths_apply()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync(r => { r.MinSeverity = Severity.Major; r.MaxComments = 1; r.IgnorePaths = "generated/"; });
        AddPull(app);
        app.GitHub.Files[1].Add(new GhFile("web/package-lock.json", "modified", 1, 1, Patch, null));
        app.GitHub.Files[1].Add(new GhFile("src/generated/x.cs", "modified", 1, 1, Patch, null));
        app.Ai.Reply = _ => Task.FromResult("""
            {"summary":"s","risk":"high","findings":[
              {"path":"src/app.cs","start_line":null,"line":2,"severity":"major","category":"bug","title":"A","body":"b","suggestion":null},
              {"path":"src/app.cs","start_line":null,"line":3,"severity":"critical","category":"security","title":"B","body":"b","suggestion":null},
              {"path":"src/app.cs","start_line":null,"line":3,"severity":"minor","category":"style","title":"C","body":"b","suggestion":null},
              {"path":"made/up.cs","start_line":null,"line":3,"severity":"critical","category":"bug","title":"D","body":"b","suggestion":null}]}
            """);
        await SendAsync(app);
        var review = Assert.Single(await app.DrainAsync());
        Assert.Equal("B", Assert.Single(review.Findings).Title);
        Assert.Equal((1, 2), (review.FilesReviewed, review.FilesSkipped));
        Assert.Contains("1 less severe finding left out", app.GitHub.Reviews.Single().Body);
        Assert.DoesNotContain("package-lock", app.Ai.Requests.Single().User);
    }

    [Fact]
    public async Task Unreadable_reply_is_retried_once_then_reported()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        AddPull(app);
        app.Ai.Reply = _ => Task.FromResult("I think it is fine!");
        await SendAsync(app);
        var review = Assert.Single(await app.DrainAsync());
        Assert.Equal(ReviewStatus.Failed, review.Status);
        Assert.Equal(2, app.Ai.Requests.Count);
        Assert.Empty(app.GitHub.Reviews);

        var detail = await admin.GetFromJsonAsync<ReviewDetail>($"/api/reviews/{review.Id}", GanderFactory.Json);
        Assert.Contains("expected format", detail!.Error);
    }

    [Fact]
    public async Task Dry_run_uses_the_chosen_prompt_and_posts_nothing()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        AddPull(app);
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2));
        var prompt = await (await admin.PostAsJsonAsync("/api/prompts", new { name = "Haiku", content = "Review in haiku." }))
            .Content.ReadFromJsonAsync<PromptDto>();
        (await admin.PostAsJsonAsync("/api/reviews", new { repositoryId = 1, prNumber = 1, dryRun = true, promptId = prompt!.Id })).EnsureSuccessStatusCode();

        var review = Assert.Single(await app.DrainAsync());
        Assert.Single(review.Findings);
        Assert.Contains("Review in haiku.", app.Ai.Requests.Single().System);
        Assert.Empty(app.GitHub.Reviews);

        // A dry run must not stop the real review of the same commit.
        await SendAsync(app);
        await app.DrainAsync();
        Assert.Single(app.GitHub.Reviews);
    }

    [Theory]
    [InlineData("MEMBER", 1)]
    [InlineData("NONE", 0)]
    public async Task Review_command_works_for_collaborators_only(string association, int expected)
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        AddPull(app);
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("issue_comment", new
        {
            action = "created",
            repository = app.GitHub.Repositories[0],
            issue = new { number = 1, pull_request = new { url = "x" } },
            comment = new GhIssueComment(9, "/gander review", association, new GhAccount("dev", "User", null)),
        }))).EnsureSuccessStatusCode();
        Assert.Equal(expected, (await app.DrainAsync()).Count);
    }

    [Fact]
    public async Task Polling_reviews_new_pull_requests_but_not_the_backlog()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        AddPull(app, 1);
        app.GitHub.AddPull(2, "old", createdAt: DateTime.UtcNow.AddDays(-3));
        for (var i = 0; i < 2; i++)
        {
            await using var scope = app.Services.CreateAsyncScope();
            await app.Services.GetRequiredService<PullRequestPoller>().PollAsync(scope.ServiceProvider, default);
        }
        Assert.Equal(1, Assert.Single(await app.DrainAsync()).PrNumber);
    }

    [Fact]
    public async Task Pull_requests_from_deleted_accounts_are_reviewed()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        AddPull(app);
        app.GitHub.Pulls[1] = app.GitHub.Pulls[1] with { User = null };
        await SendAsync(app);
        var review = Assert.Single(await app.DrainAsync());
        Assert.Equal((ReviewStatus.Completed, "ghost"), (review.Status, review.PrAuthor));
    }

    [Fact]
    public async Task Editing_a_prompt_keeps_the_version_history()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        await admin.PutAsJsonAsync("/api/prompts/1", new { name = "Renamed", content = DatabaseInitializer.DefaultPrompt });
        var prompt = await admin.GetFromJsonAsync<PromptDto>("/api/prompts/1");
        Assert.Equal(("Renamed", 1), (prompt!.Name, prompt.Version));
        await admin.PutAsJsonAsync("/api/prompts/1", new { name = "Renamed", content = "New text" });
        Assert.Equal(2, (await admin.GetFromJsonAsync<PromptDto>("/api/prompts/1"))!.Version);
        Assert.Equal(2, (await admin.GetFromJsonAsync<List<JsonElement>>("/api/prompts/1/versions"))!.Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync("/api/prompts/1")).StatusCode);
    }

    [Fact]
    public async Task Review_list_can_be_filtered()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        AddPull(app);
        await SendAsync(app);
        await app.DrainAsync();
        async Task<int> CountAsync(string query) => (await admin.GetFromJsonAsync<JsonElement>("/api/reviews" + query)).GetProperty("total").GetInt32();
        Assert.Equal(1, await CountAsync("?status=completed&risk=low&search=%231"));
        Assert.Equal(0, await CountAsync("?status=failed"));
        Assert.Equal(0, await CountAsync("?search=nothing"));
    }
}

public class DiffTests
{
    private readonly DiffFile _diff = new("a", "@@ -1,2 +1,3 @@\n a\n+b\n c\n@@ -10,1 +11,1 @@\n-x\n+y\n\\ No newline at end of file");

    [Theory]
    [InlineData(null, 1, true)]
    [InlineData(null, 3, true)]
    [InlineData(1, 3, true)]
    [InlineData(null, 11, true)]
    [InlineData(null, 4, false)]
    [InlineData(null, 12, false)]
    [InlineData(3, 1, false)]
    [InlineData(2, 11, false)] // Spans two hunks.
    [InlineData(null, null, false)]
    public void Knows_which_lines_accept_comments(int? start, int? end, bool expected) => Assert.Equal(expected, _diff.CanComment(start, end));

    [Theory]
    [InlineData("deep/yarn.lock", true)]
    [InlineData("a/node_modules/b.js", true)]
    [InlineData("docs/api/x.md", true)]
    [InlineData("other/docs/api/x.md", false)]
    [InlineData("x.gen.ts", true)]
    [InlineData("src/a.ts", false)]
    public void Ignore_patterns_follow_gitignore(string path, bool ignored) =>
        Assert.Equal(ignored, new IgnoreFilter("# comment\ndocs/api/\n*.gen.ts").IsIgnored(path));

    [Fact]
    public void Clean_defuses_mentions_but_leaves_code() =>
        Assert.Equal("hi @\u200bbob `@Component` a@b.co\n```\n@x\n``` &lt;!--", ReviewComment.Clean("hi @bob `@Component` a@b.co\n```\n@x\n``` <!--"));

    [Theory]
    [InlineData("![x](https://evil.test/?q=code)", "!\\[x](https://evil.test/?q=code)")]
    [InlineData("a <IMG src='//evil.test'> b", "a &lt;IMG src='//evil.test'> b")]
    [InlineData("\\` ![x](https://evil.test) \\`", "\\` !\u200b[x](https://evil.test) \\`")] // Escaped backticks are not code to GitHub.
    [InlineData("`vec![1]` and `List<int>` and 1 < 2", "`vec![1]` and `List<int>` and 1 < 2")]
    public void Comments_cannot_load_images(string text, string expected) => Assert.Equal(expected, ReviewComment.Clean(text));
}
