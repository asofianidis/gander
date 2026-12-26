using System.Net.Http.Json;
using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Reviews;

namespace Gander.Tests;

public class SecondLookTests
{
    private const string TwoFindings = """
        {"summary":"S.","risk":"high","findings":[
        {"path":"src/app.cs","start_line":null,"line":2,"severity":"critical","category":"bug","title":"Not a bug","body":"B","suggestion":null},
        {"path":"src/app.cs","start_line":null,"line":2,"severity":"minor","category":"style","title":"Name","body":"B","suggestion":null}]}
        """;

    private static async Task<(GanderFactory, Review)> RunAsync(Func<string> verdicts, bool on = true)
    {
        var app = new GanderFactory();
        await app.CreateReadyAsync(r => r.DoubleCheck = on);
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [new GhFile("src/app.cs", "added", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null)];
        app.Ai.Reply = r => Task.FromResult(r.System == SecondLook.System ? verdicts() : TwoFindings);
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request",
            new { action = "opened", repository = app.GitHub.Repositories[0], pull_request = app.GitHub.Pulls[1] }))).EnsureSuccessStatusCode();
        return (app, Assert.Single(await app.DrainAsync()));
    }

    [Fact]
    public async Task Findings_proven_wrong_are_left_out_and_listed()
    {
        var (app, review) = await RunAsync(() => """{"verdicts":[{"id":1,"reason":"Line 1 checks it.","verdict":"wrong"},{"id":9,"reason":"?","verdict":"wrong"}]}""");
        await using var _ = app;
        Assert.Equal("Name", Assert.Single(review.Findings).Title);
        Assert.Equal("src/app.cs: Not a bug. Line 1 checks it.", review.DroppedFindings);
        Assert.Equal(RiskLevel.Medium, review.Risk);
        Assert.Equal(12, review.CostUsd!.Value, 6);
        Assert.Contains("1 finding left out after a second look.", Assert.Single(app.GitHub.Reviews).Body);
        var asked = app.Ai.Requests.Last().User;
        Assert.Contains("[1] src/app.cs:2 Critical Bug: Not a bug", asked);
        Assert.DoesNotContain("Name", asked); // Minor ones are not worth another request.
    }

    [Theory]
    [InlineData("""{"verdicts":[{"id":1,"reason":"Maybe.","verdict":"unsure"}]}""")]
    [InlineData("""{"verdicts":[]}""")]
    [InlineData("nonsense")]
    [InlineData(null)]
    public async Task Anything_short_of_proof_keeps_the_finding(string? verdicts)
    {
        var (app, review) = await RunAsync(() => verdicts ?? throw new AiException("Busy.", transient: true));
        await using var _ = app;
        Assert.Equal((ReviewStatus.Completed, 2, ""), (review.Status, review.Findings.Count, review.DroppedFindings));
    }

    [Fact]
    public async Task It_is_off_by_default()
    {
        Assert.False(new Repository { FullName = "a/b" }.DoubleCheck);
        var (app, _) = await RunAsync(() => throw new InvalidOperationException(), on: false);
        await using var _ = app;
        Assert.Single(app.Ai.Requests);
    }
}
