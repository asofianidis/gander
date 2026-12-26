using System.Net.Http.Json;
using Gander.Api.Analytics;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;

namespace Gander.Tests;

public class FindingStateTests
{
    private static GhFile File(string path) => new(path, "added", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null);

    private static async Task SendAsync(GanderFactory app, string action) =>
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request",
            new { action, repository = app.GitHub.Repositories[0], pull_request = app.GitHub.Pulls[1] }))).EnsureSuccessStatusCode();

    /// <summary>Opens a pull request whose first review finds one critical problem in a.cs.</summary>
    private static async Task<(GanderFactory App, HttpClient Admin)> WithFindingAsync()
    {
        var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [File("a.cs"), File("b.cs")];
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2, "critical", "a.cs"));
        await SendAsync(app, "opened");
        await app.DrainAsync();
        app.Ai.Reply = _ => Task.FromResult(FakeAi.Clean);
        return (app, admin);
    }

    private static Task<HttpResponseMessage> ReviewAsync(HttpClient admin) =>
        admin.PostAsJsonAsync("/api/reviews", new { repositoryId = 1, prNumber = 1, dryRun = false });

    [Fact]
    public async Task Open_findings_stay_visible_until_fixed()
    {
        var (app, admin) = await WithFindingAsync();
        await using var _ = app;

        await ReviewAsync(admin);
        var second = (await app.DrainAsync())[1];
        Assert.Equal(RiskLevel.High, second.Risk); // The model said low, but a critical problem is still there.
        var body = app.GitHub.Reviews.Last().Body;
        Assert.Contains("**New findings:** none", body);
        Assert.Contains("**Still open from earlier reviews:** 1 critical", body);
        Assert.Contains("[Null deref](https://github.com/acme/widgets/pull/1#discussion_r1000)", body);
        Assert.Single((await admin.GetFromJsonAsync<ReviewDetail>("/api/reviews/2", GanderFactory.Json))!.EarlierFindings);

        app.Ai.Reply = r =>
        {
            Assert.Contains("- [1] a.cs:2 Null deref", r.User);
            return Task.FromResult("""{"summary":"Fixed.","risk":"low","resolved":[1, 99],"findings":[]}""");
        };
        await ReviewAsync(admin);
        Assert.Equal(RiskLevel.Low, (await app.DrainAsync())[2].Risk);
        var finding = await app.WithDbAsync(db => db.Findings.SingleAsync());
        Assert.Equal((FindingState.Fixed, "sha1"), (finding.State, finding.FixedInSha));
        Assert.Contains("**Findings:** none · **Fixed:** 1", app.GitHub.Reviews.Last().Body);
        Assert.StartsWith("> ✅ **Fixed in sha1**", app.GitHub.Edits[1000]);
        Assert.DoesNotContain("```suggestion", app.GitHub.Edits[1000]);
        Assert.Equal("T1000", Assert.Single(app.GitHub.ResolvedThreads));

        var report = (await admin.GetFromJsonAsync<AnalyticsReport>("/api/analytics?days=7", GanderFactory.Json))!;
        Assert.Equal((1, 1), (report.Current.Fixed, Assert.Single(report.Models).Fixed));
    }

    [Fact]
    public async Task A_model_cannot_close_a_finding_in_a_file_it_was_not_shown()
    {
        var (app, _) = await WithFindingAsync();
        await using var __ = app;
        app.Ai.Reply = _ => Task.FromResult("""{"summary":"x","risk":"low","resolved":[1],"findings":[]}""");
        app.GitHub.AddPull(1, "sha2");
        app.GitHub.Comparisons["sha1...sha2"] = ["b.cs"];
        await SendAsync(app, "synchronize");
        await app.DrainAsync();
        Assert.Equal(FindingState.Open, await app.WithDbAsync(db => db.Findings.Select(f => f.State).SingleAsync()));
    }

    [Fact]
    public async Task Taking_a_file_out_of_the_pull_request_closes_its_findings()
    {
        var (app, _) = await WithFindingAsync();
        await using var __ = app;
        app.GitHub.AddPull(1, "sha2");
        app.GitHub.Files[1] = [File("b.cs")];
        await SendAsync(app, "synchronize");
        await app.DrainAsync();
        Assert.Equal(FindingState.Fixed, await app.WithDbAsync(db => db.Findings.Select(f => f.State).SingleAsync()));
    }

    [Fact]
    public async Task Dismissed_findings_are_neither_open_nor_reported_again()
    {
        var (app, admin) = await WithFindingAsync();
        await using var _ = app;
        (await admin.PutAsJsonAsync("/api/findings/1/state", new { state = "dismissed" })).EnsureSuccessStatusCode();
        Assert.StartsWith("> **Dismissed**", app.GitHub.Edits[1000]);
        await ReviewAsync(admin);
        Assert.Equal(RiskLevel.Low, (await app.DrainAsync())[1].Risk);
        Assert.DoesNotContain("Still open", app.GitHub.Reviews.Last().Body);
        Assert.Contains("- a.cs:2 Null deref", app.Ai.Requests.Last().User);
    }
}
