using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Gander.Tests;

public class GitHubTests
{
    [Fact]
    public async Task Manifest_flow_connects_an_app()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();

        var response = await admin.PostAsJsonAsync("/api/github/manifest", new { publicUrl = "https://gander.example.com/", organization = "acme" });
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var action = new Uri(json.GetProperty("action").GetString()!);
        Assert.Equal("/organizations/acme/settings/apps/new", action.AbsolutePath);
        Assert.Equal("https://gander.example.com/api/webhooks/github",
            json.GetProperty("manifest").GetProperty("hook_attributes").GetProperty("url").GetString());

        var noRedirect = app.CreateDefaultClient(new Uri("http://localhost"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await noRedirect.GetAsync("/api/github/callback?code=abc" + action.Query.Replace('?', '&'))).StatusCode);

        await admin.GetAsync("/api/github/callback?code=abc" + action.Query.Replace('?', '&'));
        var status = await admin.GetFromJsonAsync<JsonElement>("/api/github");
        var connected = Assert.Single(status.GetProperty("apps").EnumerateArray());
        Assert.Equal("gander-x", connected.GetProperty("slug").GetString());
        Assert.True(connected.GetProperty("webhookActive").GetBoolean());
        Assert.Equal("https://gander.example.com", await app.WithDbAsync(async db => (await db.Settings.SingleAsync()).PublicUrl));
    }

    [Fact]
    public async Task Forged_callback_state_is_rejected()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        await admin.GetAsync("/api/github/callback?code=abc&state=forged");
        Assert.Equal(0, await app.WithDbAsync(db => db.GitHubApps.CountAsync()));
    }

    [Fact]
    public async Task Private_instances_use_polling_instead_of_webhooks()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        var response = await admin.PostAsJsonAsync("/api/github/manifest", new { publicUrl = "http://localhost:8080" });
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var manifest = json.GetProperty("manifest");
        Assert.False(manifest.TryGetProperty("hook_attributes", out _));
        // Nothing changes until the app exists.
        Assert.Equal((null, false), await app.WithDbAsync(async db => await db.Settings.Select(s => new ValueTuple<string?, bool>(s.PublicUrl, s.PollingEnabled)).SingleAsync()));
        await admin.GetAsync("/api/github/callback?code=abc" + new Uri(json.GetProperty("action").GetString()!).Query.Replace('?', '&'));
        Assert.Equal(("http://localhost:8080", true), await app.WithDbAsync(async db => await db.Settings.Select(s => new ValueTuple<string?, bool>(s.PublicUrl, s.PollingEnabled)).SingleAsync()));
    }

    [Theory]
    [InlineData("https://gander.example.com", true)]
    [InlineData("http://localhost:8080", false)]
    [InlineData("http://192.168.1.4", false)]
    [InlineData("http://gander:8080", false)]
    [InlineData("http://203.0.113.9", true)]
    public void Detects_addresses_github_can_reach(string url, bool expected) =>
        Assert.Equal(expected, GitHubEndpoints.IsPublic(new Uri(url)));

    [Fact]
    public async Task Sync_keeps_settings_when_access_is_lost_and_regained()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        await app.ConnectGitHubAsync(admin);
        var repo = Assert.Single((await admin.GetFromJsonAsync<List<RepositoryDto>>("/api/repositories", GanderFactory.Json))!);
        Assert.True(repo.Accessible);
        (await admin.PutAsJsonAsync($"/api/repositories/{repo.Id}", repo.Settings with { Enabled = true, MaxComments = 7 }, GanderFactory.Json))
            .EnsureSuccessStatusCode();

        app.GitHub.Repositories.Clear();
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("installation_repositories", new { action = "removed" }))).EnsureSuccessStatusCode();
        repo = await admin.GetFromJsonAsync<RepositoryDto>($"/api/repositories/{repo.Id}", GanderFactory.Json);
        Assert.False(repo!.Accessible);

        app.GitHub.Repositories.Add(new GhRepository(100, "acme/renamed", false, "trunk"));
        (await admin.PostAsync("/api/github/sync", null)).EnsureSuccessStatusCode();
        repo = await admin.GetFromJsonAsync<RepositoryDto>($"/api/repositories/{repo.Id}", GanderFactory.Json);
        Assert.Equal(("acme/renamed", true, 7), (repo!.FullName, repo.Accessible, repo.Settings.MaxComments));
    }

    [Fact]
    public async Task Webhooks_with_a_bad_signature_are_rejected()
    {
        await using var app = new GanderFactory();
        await app.ConnectGitHubAsync(await app.CreateAdminAsync());
        var response = await app.CreateClient().SendAsync(FakeGitHub.Webhook("installation", new { action = "created" }, "wrong"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Credentials_are_encrypted_at_rest()
    {
        await using var app = new GanderFactory();
        await app.ConnectGitHubAsync(await app.CreateAdminAsync());
        var stored = await app.WithDbAsync(db => db.GitHubApps.SingleAsync());
        Assert.DoesNotContain("PRIVATE KEY", stored.EncryptedPrivateKey);
        Assert.NotEqual(FakeGitHub.WebhookSecret, stored.EncryptedWebhookSecret);
    }

    [Fact]
    public async Task Missed_webhooks_are_made_up_for_every_hour()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        Assert.Null(await app.WithDbAsync(db => PullRequestPoller.IntervalAsync(db, default)));
        await app.ConnectGitHubAsync(admin);
        Assert.Equal(TimeSpan.FromHours(1), await app.WithDbAsync(db => PullRequestPoller.IntervalAsync(db, default)));
        (await admin.PutAsJsonAsync("/api/settings", new { pollingEnabled = true, pollIntervalMinutes = 7 })).EnsureSuccessStatusCode();
        Assert.Equal(TimeSpan.FromMinutes(7), await app.WithDbAsync(db => PullRequestPoller.IntervalAsync(db, default)));
    }

    [Fact]
    public async Task New_repositories_start_with_the_defaults_and_existing_ones_can_be_given_them()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync(r => r.MaxComments = 7);
        var defaults = (await admin.GetFromJsonAsync<RepositorySettings>("/api/repository-defaults", GanderFactory.Json))!;
        Assert.Equal((false, 20, true), (defaults.Enabled, defaults.MaxComments, defaults.LearnFromFeedback));
        (await admin.PutAsJsonAsync("/api/repository-defaults", defaults with { Enabled = true, MaxComments = 3, BlockOn = Severity.Critical, ProviderId = 1, Model = "m" }, GanderFactory.Json)).EnsureSuccessStatusCode();
        // Settings that point at something deleted since must not break syncing.
        await app.WithDbAsync(db => db.Providers.ExecuteDeleteAsync());

        app.GitHub.Repositories.Add(new GhRepository(101, "acme/open", false, "main"));
        (await admin.PostAsync("/api/github/sync", null)).EnsureSuccessStatusCode();
        async Task<Repository> GetAsync(string name) => await app.WithDbAsync(db => db.Repositories.AsNoTracking().SingleAsync(r => r.FullName == name));
        var open = await GetAsync("acme/open");
        Assert.Equal((true, 3, Severity.Critical, true, null), (open.Enabled, open.MaxComments, open.BlockOn!.Value, open.CollaboratorsOnly, open.ProviderId));
        Assert.True(open.EnabledAt > DateTime.UtcNow.AddMinutes(-1));
        Assert.Equal(7, (await GetAsync("acme/widgets")).MaxComments);

        (await admin.PostAsJsonAsync("/api/repositories/bulk", new { ids = new[] { 1, open.Id }, enabled = false })).EnsureSuccessStatusCode();
        Assert.Equal((false, 7), ((await GetAsync("acme/widgets")).Enabled, (await GetAsync("acme/widgets")).MaxComments));
        (await admin.PostAsJsonAsync("/api/repositories/bulk", new { ids = new[] { 1 }, useDefaults = true })).EnsureSuccessStatusCode();
        Assert.Equal((false, 3), ((await GetAsync("acme/widgets")).Enabled, (await GetAsync("acme/widgets")).MaxComments));
    }
}
