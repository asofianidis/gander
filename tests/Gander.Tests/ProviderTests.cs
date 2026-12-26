using System.Net;
using System.Net.Http.Json;
using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Gander.Tests;

public class ProviderTests
{
    private static object Anthropic(string? secret = "sk-secret", string? baseUrl = null) =>
        new { name = "Claude", kind = "anthropic", defaultModel = "claude-opus-5-6", secret, baseUrl };

    [Fact]
    public async Task Secrets_are_encrypted_and_never_returned()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        var response = await admin.PostAsJsonAsync("/api/providers", Anthropic());
        Assert.DoesNotContain("sk-secret", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain("sk-secret", await admin.GetStringAsync("/api/providers"));

        var stored = await app.WithDbAsync(db => db.Providers.SingleAsync());
        Assert.True(stored.IsDefault);
        Assert.DoesNotContain("sk-secret", stored.EncryptedSecret);
        Assert.Equal("sk-secret", app.Services.GetRequiredService<SecretProtector>().Unprotect(stored.EncryptedSecret!));
    }

    [Fact]
    public async Task Blank_secret_keeps_the_stored_key_but_not_for_a_new_url()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        await admin.PostAsJsonAsync("/api/providers", Anthropic());
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/providers/1", Anthropic(secret: ""))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync("/api/providers/1", Anthropic(secret: "", baseUrl: "https://evil.example"))).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_backup_takes_over_reviews_and_replies(bool transient)
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync(r => r.Model = "ignored");
        (await admin.PostAsJsonAsync("/api/providers", new { name = "Backup", kind = "openAI", defaultModel = "gpt", secret = "k" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/providers/1", new { name = "Claude", kind = "anthropic", defaultModel = "claude-opus-5-6", fallbackProviderId = 1 })).StatusCode);
        (await admin.PutAsJsonAsync("/api/providers/1", new { name = "Claude", kind = "anthropic", defaultModel = "claude-opus-5-6", fallbackProviderId = 2 })).EnsureSuccessStatusCode();
        app.Ai.Reply = r => r.Model == "gpt" ? Task.FromResult(FakeAi.WithFinding(2)) : throw new AiException("Overloaded.", transient: transient);
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [new GhFile("src/app.cs", "added", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null)];
        (await admin.PostAsJsonAsync("/api/reviews", new { repositoryId = 1, prNumber = 1, dryRun = false })).EnsureSuccessStatusCode();

        var review = Assert.Single(await app.DrainAsync());
        Assert.Equal((ReviewStatus.Completed, "gpt", 2, "Claude failed. Overloaded."), (review.Status, review.Model, review.ProviderId, review.FallbackReason));
        Assert.Equal(["claude-opus-5-6", "gpt"], app.Ai.Requests.Select(r => r.Model));

        app.Ai.Reply = r => r.Model == "gpt" ? Task.FromResult("""{"reply":"Fair.","verdict":"withdraw"}""") : throw new AiException("Overloaded.", transient: transient);
        app.GitHub.Comments.Enqueue(new GhPostedComment(2000, "On purpose.", null, 1000, new GhAccount("dev", "User", null)));
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request_review_comment", new { action = "created", repository = app.GitHub.Repositories[0],
            comment = new GhIssueComment(2000, "On purpose.", "MEMBER", new GhAccount("dev", "User", null), 1000) }))).EnsureSuccessStatusCode();
        for (var i = 0; i < 100 && await app.WithDbAsync(db => db.ThreadReplies.AnyAsync(r => !r.Done)); i++) await Task.Delay(20);
        Assert.Equal(FindingState.Dismissed, await app.WithDbAsync(db => db.Findings.Select(f => f.State).SingleAsync()));

        // Without the backup, the same failure is final.
        (await admin.DeleteAsync("/api/providers/2")).EnsureSuccessStatusCode();
        Assert.Null(await app.WithDbAsync(db => db.Providers.Select(p => p.FallbackProviderId).SingleAsync()));
    }

    [Fact]
    public async Task When_the_backup_fails_too_the_review_fails()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        (await admin.PostAsJsonAsync("/api/providers", new { name = "Backup", kind = "openAI", defaultModel = "gpt", secret = "k", fallbackProviderId = 1 })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync("/api/providers/1", new { name = "Claude", kind = "anthropic", defaultModel = "claude-opus-5-6", fallbackProviderId = 2 })).EnsureSuccessStatusCode();
        app.Ai.Reply = r => throw new AiException($"No {r.Model}.");
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [new GhFile("src/app.cs", "added", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null)];
        (await admin.PostAsJsonAsync("/api/reviews", new { repositoryId = 1, prNumber = 1, dryRun = false })).EnsureSuccessStatusCode();
        var review = Assert.Single(await app.DrainAsync());
        Assert.Equal((ReviewStatus.Failed, "No gpt.", 2), (review.Status, review.Error, app.Ai.Requests.Count));
    }

    [Fact]
    public async Task Bedrock_can_use_the_default_credential_chain()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        var response = await admin.PostAsJsonAsync("/api/providers",
            new { name = "Bedrock", kind = "bedrock", defaultModel = "us.model", region = "us-east-1" });
        var provider = await response.Content.ReadFromJsonAsync<ProviderDto>(GanderFactory.Json);
        Assert.False(provider!.HasSecret);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/providers",
            new { name = "Bedrock", kind = "bedrock", defaultModel = "us.model", region = "us-east-1", awsAccessKeyId = "AKIA" })).StatusCode);
    }

    [Fact]
    public async Task Deleting_the_default_promotes_another_and_clears_repository_overrides()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        await app.ConnectGitHubAsync(admin);
        await admin.PostAsJsonAsync("/api/providers", Anthropic());
        await admin.PostAsJsonAsync("/api/providers", Anthropic());
        await app.WithDbAsync(db => db.Repositories.ExecuteUpdateAsync(s => s.SetProperty(r => r.ProviderId, 1).SetProperty(r => r.Model, "m")));

        (await admin.DeleteAsync("/api/providers/1")).EnsureSuccessStatusCode();

        Assert.True(await app.WithDbAsync(async db => (await db.Providers.SingleAsync()).IsDefault));
        var repo = await app.WithDbAsync(db => db.Repositories.SingleAsync());
        Assert.Null(repo.ProviderId);
        Assert.Null(repo.Model);
    }

    [Fact]
    public async Task Prices_are_seeded_and_replaceable()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        Assert.Contains((await admin.GetFromJsonAsync<List<ModelPriceDto>>("/api/model-prices"))!, p => p.Model == "claude-opus-5-6");
        (await admin.PutAsJsonAsync("/api/model-prices", new[] { new ModelPriceDto("m", 1, 2) })).EnsureSuccessStatusCode();
        Assert.Equal(new ModelPriceDto("m", 1, 2), Assert.Single((await admin.GetFromJsonAsync<List<ModelPriceDto>>("/api/model-prices"))!));
    }
}
