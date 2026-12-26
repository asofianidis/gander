using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Reviews;

namespace Gander.Tests;

public class ComparisonTests
{
    [Fact]
    public async Task Both_sides_run_on_every_pull_request_and_nothing_is_posted()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        foreach (var number in new[] { 1, 2 })
        {
            app.GitHub.AddPull(number, $"sha{number}");
            app.GitHub.Files[number] = [new GhFile("src/app.cs", "added", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null)];
        }
        var prompt = await (await admin.PostAsJsonAsync("/api/prompts", new { name = "Strict", content = "Be strict." })).Content.ReadFromJsonAsync<PromptDto>();
        app.Ai.Reply = r => Task.FromResult(FakeAi.WithFinding(r.System.Contains("Be strict.") ? 2 : 1));

        var body = new { repositoryId = 1, prNumbers = new[] { 1, 2, 2 }, a = new { }, b = new { promptId = prompt!.Id, providerId = 1, model = "claude-haiku-5-5" } };
        var created = await admin.PostAsJsonAsync("/api/comparisons", body);
        created.EnsureSuccessStatusCode();
        await app.DrainAsync();

        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var result = (await admin.GetFromJsonAsync<ComparisonDetail>($"/api/comparisons/{id}", GanderFactory.Json))!;
        Assert.Equal(new VariantDto("General review", 1, "claude-opus-5-6"), result.A);
        Assert.Equal(new VariantDto("Strict", 1, "claude-haiku-5-5"), result.B);
        Assert.Equal([2, 1], result.Pulls.Select(p => p.PrNumber));
        Assert.All(result.Pulls, p => Assert.True(p.A.Findings.Single().Shared && p.B.Findings.Single().Shared));
        Assert.Equal((6, 0.15), (Math.Round(result.Pulls[0].A.CostUsd!.Value, 6), Math.Round(result.Pulls[0].B.CostUsd!.Value, 6)));
        Assert.Equal(["claude-haiku-5-5", "claude-opus-5-6"], app.Ai.Requests.Select(r => r.Model).Distinct().Order());

        Assert.Empty(app.GitHub.Reviews);
        Assert.Empty(app.GitHub.Checks);
        Assert.Equal(0, (await admin.GetFromJsonAsync<JsonElement>("/api/reviews")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await admin.GetFromJsonAsync<JsonElement>("/api/comparisons")).GetArrayLength());
    }

    [Fact]
    public async Task Mistakes_are_caught_before_anything_runs()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        app.GitHub.AddPull(1);
        async Task<HttpStatusCode> PostAsync(int[] numbers, object b) =>
            (await admin.PostAsJsonAsync("/api/comparisons", new { repositoryId = 1, prNumbers = numbers, a = new { }, b })).StatusCode;
        var haiku = new { providerId = 1, model = "claude-haiku-5-5" };
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync([1], new { providerId = 1 }));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync([], haiku));
        Assert.Equal(HttpStatusCode.NotFound, await PostAsync([1, 99], haiku));
        Assert.Empty(await app.DrainAsync());
    }

    [Fact]
    public void Findings_match_by_place_and_only_once()
    {
        static Finding At(string path, int? line) => new() { Path = path, Line = line, Title = "", Body = "" };
        Finding[] a = [At("x", 10), At("x", 11), At("y", null), At("z", 1)];
        Finding[] b = [At("x", 12), At("y", null), At("z", 9)];
        var shared = ComparisonEndpoints.Match(a, b);
        Assert.Equal([a[0], a[2], b[0], b[1]], a.Concat(b).Where(shared.Contains));
    }
}
