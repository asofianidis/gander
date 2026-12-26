using System.Net;
using System.Net.Http.Json;
using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;

namespace Gander.Tests;

public class SpendTests
{
    private static GhFile File(string path, int size = 1) => new(path, "added", 1, 0, "@@ -1,1 +1,2 @@\n a\n+" + new string('x', size), null);

    private static async Task SendAsync(GanderFactory app, string action = "opened") =>
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request",
            new { action, repository = app.GitHub.Repositories[0], pull_request = app.GitHub.Pulls[1] }))).EnsureSuccessStatusCode();

    private static async Task SetBudgetAsync(HttpClient admin, double? usd) =>
        (await admin.PutAsJsonAsync("/api/settings", new { pollingEnabled = false, pollIntervalMinutes = 5, monthlyBudgetUsd = usd })).EnsureSuccessStatusCode();

    [Fact]
    public async Task Budget_stops_a_review_partway_and_then_blocks_new_ones()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        await SetBudgetAsync(admin, 5); // One call costs $6.
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [File("a.cs", 150_000), File("b.cs", 150_000)];
        await SendAsync(app);
        Assert.Equal(ReviewStatus.Completed, Assert.Single(await app.DrainAsync()).Status);
        Assert.Single(app.Ai.Requests);
        Assert.Contains("`b.cs` (the monthly budget ran out)", Assert.Single(app.GitHub.Reviews).Body);

        app.GitHub.AddPull(1, "sha2");
        await SendAsync(app, "synchronize");
        var skipped = (await app.DrainAsync())[1];
        Assert.Equal((ReviewStatus.Skipped, SpendBudget.UsedUp), (skipped.Status, skipped.Error));
        Assert.Single(app.Ai.Requests);
        Assert.Empty(app.GitHub.Conversation);

        var manual = new { repositoryId = 1, prNumber = 1, dryRun = true };
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/reviews", manual)).StatusCode);
        Assert.Equal(6, (await admin.GetFromJsonAsync<SettingsDto>("/api/settings"))!.SpentThisMonthUsd);
        await SetBudgetAsync(admin, null);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/reviews", manual)).StatusCode);
        await app.DrainAsync();
    }

    [Fact]
    public async Task Last_months_spend_does_not_count()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [File("a.cs")];
        await SendAsync(app);
        await app.DrainAsync();
        await app.WithDbAsync(db => db.Reviews.ExecuteUpdateAsync(s => s.SetProperty(r => r.QueuedAt, DateTime.UtcNow.AddDays(-32))));
        Assert.Equal(0, (await admin.GetFromJsonAsync<SettingsDto>("/api/settings"))!.SpentThisMonthUsd);
    }

    [Fact]
    public async Task A_push_stops_the_review_it_replaces_before_the_next_part()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [File("a.cs", 150_000), File("b.cs", 150_000)];
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        app.Ai.Reply = async _ => { started.TrySetResult(); await release.Task; return FakeAi.Clean; };
        await SendAsync(app);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        app.GitHub.AddPull(1, "sha2");
        app.GitHub.Files[1] = [File("a.cs")];
        await SendAsync(app, "synchronize");
        release.SetResult();
        Assert.Equal([ReviewStatus.Superseded, ReviewStatus.Completed], (await app.DrainAsync()).Select(r => r.Status));
        Assert.Equal(2, app.Ai.Requests.Count); // Three without stopping early.
    }

    [Fact]
    public async Task Running_and_waiting_reviews_can_be_cancelled()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [File("a.cs")];
        var started = new TaskCompletionSource();
        app.Ai.Stall = async ct => { started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); };
        await SendAsync(app);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        (await admin.PostAsync("/api/reviews/1/cancel", null)).EnsureSuccessStatusCode();
        Assert.Equal(ReviewStatus.Cancelled, Assert.Single(await app.DrainAsync()).Status);
        Assert.Empty(app.GitHub.Reviews);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync("/api/reviews/1/cancel", null)).StatusCode);

        await app.WithDbAsync(db => db.Reviews.ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Status, ReviewStatus.Queued).SetProperty(r => r.NextAttemptAt, DateTime.UtcNow.AddHours(1))));
        (await admin.PostAsync("/api/reviews/1/cancel", null)).EnsureSuccessStatusCode();
        Assert.Equal(ReviewStatus.Cancelled, Assert.Single(await app.DrainAsync()).Status);
    }

    [Fact]
    public async Task A_push_reviews_only_what_changed_or_was_missed()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [File("a.cs"), File("b.cs"), File("missed.cs", 239_900)];
        app.Ai.Reply = r => r.User.Contains("path=\"missed.cs\"") ? throw new AiException("Declined.") : Task.FromResult(FakeAi.Clean);
        await SendAsync(app);
        await app.DrainAsync();
        app.Ai.Requests.Clear();
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2, path: "b.cs"));

        app.GitHub.AddPull(1, "sha2");
        app.GitHub.Comparisons["sha1...sha2"] = ["b.cs", "merged-from-main.cs"];
        await SendAsync(app, "synchronize");
        Assert.Equal("sha1", (await app.DrainAsync())[1].SinceSha);
        var sent = string.Concat(app.Ai.Requests.Select(r => r.User));
        Assert.DoesNotContain("path=\"a.cs\"", sent);
        Assert.Contains("path=\"b.cs\"", sent);
        Assert.Contains("path=\"missed.cs\"", sent);
        Assert.Contains("reviewed before: a.cs", sent);
        Assert.Contains("Reviewed 2 files changed since sha1", app.GitHub.Reviews.Last().Body);

        // Someone asking for a review gets all of it.
        app.Ai.Requests.Clear();
        (await admin.PostAsJsonAsync("/api/reviews", new { repositoryId = 1, prNumber = 1, dryRun = false })).EnsureSuccessStatusCode();
        await app.DrainAsync();
        Assert.Contains(app.Ai.Requests, r => r.User.Contains("path=\"a.cs\""));
    }

    [Fact]
    public async Task Public_repositories_start_out_limited_to_collaborators()
    {
        await using var app = new GanderFactory();
        app.GitHub.Repositories.Add(new GhRepository(101, "acme/open", false, "main"));
        await app.ConnectGitHubAsync(await app.CreateAdminAsync());
        var limited = await app.WithDbAsync(db => db.Repositories.OrderBy(r => r.GitHubId).Select(r => r.CollaboratorsOnly).ToListAsync());
        Assert.Equal([false, true], limited);
    }
}
