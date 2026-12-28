using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Gander.Tests;

public class SeveralAppsTests
{
    private const string OtherSecret = "other-secret";
    private static readonly GhRepository Api = new(200, "globex/api", true, "main");
    private static readonly GhRepository Widgets = new(100, "acme/widgets", true, "main");

    /// <summary>App 1 sees acme/widgets and app 2 sees globex/api, both turned on.</summary>
    private static async Task<HttpClient> CreateAsync(GanderFactory app, params GhRepository[] visible)
    {
        app.GitHub.OtherApps[2] = visible.Length > 0 ? [.. visible] : [Api];
        var admin = await app.CreateReadyAsync();
        (await GanderFactory.ConnectOtherAppAsync(admin, 2, OtherSecret)).EnsureSuccessStatusCode();
        await app.WithDbAsync(db => db.Repositories.ExecuteUpdateAsync(s => s.SetProperty(r => r.Enabled, true).SetProperty(r => r.EnabledAt, DateTime.UtcNow.AddHours(-1))));
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [new GhFile("src/app.cs", "added", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null)];
        return admin;
    }

    private static HttpRequestMessage Opened(GanderFactory app, GhRepository repo, string secret, long? appId = null) =>
        FakeGitHub.Webhook("pull_request", new { action = "opened", repository = repo, pull_request = app.GitHub.Pulls[1] }, secret, appId);

    private static Task<List<string>> AccessAsync(GanderFactory app) =>
        app.WithDbAsync(db => db.Repositories.OrderBy(r => r.GitHubId).Select(r => r.FullName + ":" + (r.Installation == null ? "none" : r.Installation.GitHubApp.AppId.ToString())).ToListAsync());

    [Theory]
    [InlineData(null)]
    [InlineData(2L)]
    [InlineData(1L)] // The header is not signed, so a wrong one changes nothing.
    public async Task Each_app_reviews_its_own_repositories(long? header)
    {
        await using var app = new GanderFactory();
        await CreateAsync(app);
        Assert.Equal(["acme/widgets:1", "globex/api:2"], await AccessAsync(app));

        (await app.CreateClient().SendAsync(Opened(app, Api, OtherSecret, header))).EnsureSuccessStatusCode();
        await app.DrainAsync();
        Assert.Equal("tok-20", Assert.Single(app.GitHub.ReviewTokens));

        (await app.CreateClient().SendAsync(Opened(app, Widgets, FakeGitHub.WebhookSecret, 1))).EnsureSuccessStatusCode();
        await app.DrainAsync();
        Assert.Equal(["tok-20", "tok-10"], app.GitHub.ReviewTokens);
    }

    [Fact]
    public async Task An_app_cannot_start_reviews_in_repositories_of_another()
    {
        await using var app = new GanderFactory();
        await CreateAsync(app);
        (await app.CreateClient().SendAsync(Opened(app, Widgets, OtherSecret, 2))).EnsureSuccessStatusCode();
        (await app.CreateClient().SendAsync(Opened(app, Widgets, OtherSecret, 1))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().SendAsync(Opened(app, Widgets, "wrong", 1))).StatusCode);
        Assert.Empty(await app.DrainAsync());
    }

    [Fact]
    public async Task A_repository_two_apps_can_see_is_reviewed_once_and_moves_when_the_first_loses_it()
    {
        await using var app = new GanderFactory();
        var admin = await CreateAsync(app, Widgets, Api);
        (await app.CreateClient().SendAsync(Opened(app, Widgets, FakeGitHub.WebhookSecret))).EnsureSuccessStatusCode();
        (await app.CreateClient().SendAsync(Opened(app, Widgets, OtherSecret))).EnsureSuccessStatusCode();
        Assert.Single(await app.DrainAsync());
        Assert.Equal(["acme/widgets:1", "globex/api:2"], await AccessAsync(app));

        app.GitHub.Repositories.Clear();
        (await admin.PostAsync("/api/github/sync", null)).EnsureSuccessStatusCode();
        Assert.Equal(["acme/widgets:2", "globex/api:2"], await AccessAsync(app));
    }

    [Fact]
    public async Task Disconnecting_one_leaves_the_other_and_the_history()
    {
        await using var app = new GanderFactory();
        var admin = await CreateAsync(app);
        (await app.CreateClient().SendAsync(Opened(app, Api, OtherSecret))).EnsureSuccessStatusCode();
        await app.DrainAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync("/api/github/apps/9")).StatusCode);
        (await admin.DeleteAsync("/api/github/apps/2")).EnsureSuccessStatusCode();
        Assert.Equal(["acme/widgets:1", "globex/api:none"], await AccessAsync(app));
        Assert.Single(await app.DrainAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().SendAsync(Opened(app, Api, OtherSecret))).StatusCode);
        var audit = await admin.GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Equal("Disconnected the GitHub App Gander 2", audit.GetProperty("items")[0].GetProperty("what").GetString());
    }

    [Fact]
    public async Task An_app_deleted_on_GitHub_does_not_hold_up_the_others()
    {
        await using var app = new GanderFactory();
        var admin = await CreateAsync(app);
        app.GitHub.DeletedApps.Add(1);
        app.GitHub.OtherApps[2].Add(new GhRepository(201, "globex/web", true, "main"));
        var response = await admin.PostAsync("/api/github/sync", null);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("Could not sync Gander 1", await response.Content.ReadAsStringAsync());
        Assert.Equal(["acme/widgets:1", "globex/api:2", "globex/web:2"], await AccessAsync(app));

        app.GitHub.OtherApps[3] = [new GhRepository(300, "globex/more", true, "main")];
        (await GanderFactory.ConnectOtherAppAsync(admin, 3, null)).EnsureSuccessStatusCode();
        (await admin.DeleteAsync("/api/github/apps/1")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task The_same_app_cannot_be_connected_twice()
    {
        await using var app = new GanderFactory();
        var admin = await CreateAsync(app);
        Assert.Equal(HttpStatusCode.Conflict, (await GanderFactory.ConnectOtherAppAsync(admin, 2, OtherSecret)).StatusCode);
        Assert.Equal(2, await app.WithDbAsync(db => db.GitHubApps.CountAsync()));
    }

    [Fact]
    public async Task Connecting_an_app_with_webhooks_keeps_polling_for_the_ones_without()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        (await admin.PutAsJsonAsync("/api/settings", new { pollingEnabled = true, pollIntervalMinutes = 5 })).EnsureSuccessStatusCode();
        var response = await admin.PostAsJsonAsync("/api/github/manifest", new { publicUrl = "https://gander.example.com" });
        var action = new Uri((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("action").GetString()!);
        await admin.GetAsync("/api/github/callback?code=abc" + action.Query.Replace('?', '&'));
        Assert.Equal(2, await app.WithDbAsync(db => db.GitHubApps.CountAsync()));
        Assert.True(await app.WithDbAsync(async db => (await db.Settings.SingleAsync()).PollingEnabled));
    }

    [Fact]
    public async Task Pages_can_be_narrowed_down_to_one_organization()
    {
        await using var app = new GanderFactory();
        var admin = await CreateAsync(app);
        (await app.CreateClient().SendAsync(Opened(app, Api, OtherSecret))).EnsureSuccessStatusCode();
        await app.DrainAsync();
        foreach (var (owner, expected) in new[] { ("", 1), ("globex", 1), ("acme", 0), ("glob", 0) })
        {
            Assert.Equal(expected, (await admin.GetFromJsonAsync<JsonElement>($"/api/reviews?owner={owner}")).GetProperty("total").GetInt32());
            Assert.Equal(expected, (await admin.GetFromJsonAsync<JsonElement>($"/api/analytics?owner={owner}")).GetProperty("current").GetProperty("reviews").GetInt32());
        }
    }

    [Fact]
    public async Task Members_only_see_the_apps_of_their_repositories()
    {
        await using var app = new GanderFactory();
        var admin = await CreateAsync(app);
        (await admin.PostAsJsonAsync("/api/users", new { email = "m@example.com", name = "M", password = GanderFactory.Password, role = "member" })).EnsureSuccessStatusCode();
        var globex = await app.WithDbAsync(db => db.Repositories.Where(r => r.GitHubId == 200).Select(r => r.Id).SingleAsync());
        (await admin.PutAsJsonAsync("/api/users/2", new { role = "member", canReview = false, repositoryIds = new[] { globex } })).EnsureSuccessStatusCode();
        var member = app.CreateClient();
        (await member.PostAsJsonAsync("/api/auth/login", new { email = "m@example.com", password = GanderFactory.Password })).EnsureSuccessStatusCode();
        var status = await member.GetStringAsync("/api/github");
        Assert.Contains("globex", status);
        Assert.DoesNotContain("acme", status);

        app.GitHub.DeletedApps.Add(1);
        Assert.DoesNotContain("Gander 1", await InstalledAsync(app, member, null));
        Assert.Contains("Gander 1", await InstalledAsync(app, admin, null));
        Assert.Equal("/repositories", await InstalledAsync(app, admin, 20));
        Assert.Contains("Gander 1", await InstalledAsync(app, admin, 10));
    }

    /// <summary>Where the browser ends up after installing an app on GitHub.</summary>
    private static async Task<string> InstalledAsync(GanderFactory app, HttpClient client, long? installation)
    {
        var response = await client.GetAsync("/api/github/installed" + (installation is null ? "" : $"?installation_id={installation}&setup_action=install"));
        return Uri.UnescapeDataString(response.RequestMessage!.RequestUri!.PathAndQuery);
    }

    [Theory]
    [InlineData(false)] // Disconnected here.
    [InlineData(true)] // Deleted on GitHub.
    public async Task Taking_over_a_repository_includes_its_checks(bool deletedOnGitHub)
    {
        await using var app = new GanderFactory();
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2));
        var admin = await CreateAsync(app, Widgets, Api);
        await app.WithDbAsync(db => db.Repositories.ExecuteUpdateAsync(s => s.SetProperty(r => r.BlockOn, Severity.Major)));
        (await app.CreateClient().SendAsync(Opened(app, Widgets, FakeGitHub.WebhookSecret))).EnsureSuccessStatusCode();
        await app.DrainAsync();
        for (var i = 0; i < 100 && app.GitHub.Checks.Any(c => c.Conclusion is null); i++) await Task.Delay(20);
        Assert.Equal("failure", Assert.Single(app.GitHub.Checks).Conclusion);

        if (deletedOnGitHub)
        {
            app.GitHub.DeletedApps.Add(1);
            Assert.Equal(HttpStatusCode.BadGateway, (await admin.PostAsync("/api/github/sync", null)).StatusCode);
        }
        else (await admin.DeleteAsync("/api/github/apps/1")).EnsureSuccessStatusCode();
        Assert.Equal(["acme/widgets:2", "globex/api:2"], await AccessAsync(app));

        (await admin.PutAsJsonAsync("/api/findings/1/state", new { state = "dismissed" })).EnsureSuccessStatusCode();
        Assert.Equal(("sha1", "success"), (app.GitHub.Checks.Last().Sha, app.GitHub.Checks.Last().Conclusion));
        Assert.Equal(2, app.GitHub.Checks.Count);
    }

    [Fact]
    public async Task An_app_whose_secrets_cannot_be_read_does_not_hold_up_the_others()
    {
        await using var app = new GanderFactory();
        var admin = await CreateAsync(app);
        await app.WithDbAsync(db => db.GitHubApps.Where(a => a.AppId == 1).ExecuteUpdateAsync(s => s.SetProperty(a => a.EncryptedPrivateKey, "x").SetProperty(a => a.EncryptedWebhookSecret, "x")));
        app.GitHub.OtherApps[3] = [new GhRepository(300, "globex/more", true, "main")];
        (await GanderFactory.ConnectOtherAppAsync(admin, 3, null)).EnsureSuccessStatusCode();
        Assert.Equal(["acme/widgets:1", "globex/api:2", "globex/more:3"], await AccessAsync(app));
        (await app.CreateClient().SendAsync(Opened(app, Api, OtherSecret, 1))).EnsureSuccessStatusCode();
        Assert.Single(await app.DrainAsync());
        (await admin.DeleteAsync("/api/github/apps/3")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Disconnecting_during_a_sync_waits_for_it()
    {
        await using var app = new GanderFactory();
        var admin = await CreateAsync(app);
        Task<HttpResponseMessage>? disconnecting = null;
        app.GitHub.OnListRepositories = async () =>
        {
            if (disconnecting is not null) return;
            disconnecting = admin.DeleteAsync("/api/github/apps/2");
            await Task.Delay(300);
        };
        app.GitHub.OtherApps[2].Add(new GhRepository(201, "globex/web", true, "main"));
        (await admin.PostAsync("/api/github/sync", null)).EnsureSuccessStatusCode();
        (await disconnecting!).EnsureSuccessStatusCode();
        Assert.Equal(["acme/widgets:1", "globex/api:none", "globex/web:none"], await AccessAsync(app));
    }

    [Fact]
    public async Task Disconnecting_both_at_once_works_and_is_recorded()
    {
        await using var app = new GanderFactory();
        var admin = await CreateAsync(app);
        foreach (var response in await Task.WhenAll(admin.DeleteAsync("/api/github/apps/1"), admin.DeleteAsync("/api/github/apps/2"))) response.EnsureSuccessStatusCode();
        Assert.Equal(2, await app.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.What.StartsWith("Disconnected"))));
    }

    [Fact]
    public async Task Upgrading_gives_existing_installations_to_the_app_there_was()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gander-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new GanderDb(new DbContextOptionsBuilder<GanderDb>().UseSqlite($"Data Source={path};Pooling=False").Options);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("MergedPulls");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO GitHubApps (Id, AppId, Slug, Name, OwnerLogin, HtmlUrl, EncryptedPrivateKey, WebhookActive, CreatedAt) VALUES (4, 77, 's', 'n', 'acme', 'u', 'k', 1, '2026-12-01 00:00:00');
                INSERT INTO Installations (Id, GitHubId, AccountLogin, AccountType, Suspended, MissingAccess) VALUES (6, 10, 'acme', 'Organization', 0, '');
                INSERT INTO Repositories (Id, GitHubId, InstallationId, FullName, Private, DefaultBranch, Enabled, ReviewOnPush, ReviewDrafts, ReviewBots, CollaboratorsOnly, IncludeFileContext, MinSeverity, MaxComments, IgnorePaths, DoubleCheck)
                VALUES (8, 100, 6, 'acme/widgets', 1, 'main', 1, 1, 0, 0, 0, 1, 1, 20, '', 0);
                """);
            await migrator.MigrateAsync();
            var repo = await db.Repositories.Include(r => r.Installation!.GitHubApp).SingleAsync();
            Assert.Equal((true, 77), (repo.Enabled, repo.Installation!.GitHubApp.AppId));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }
}
