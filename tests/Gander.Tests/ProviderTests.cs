using System.Net;
using System.Net.Http.Json;
using Gander.Api.Ai;
using Gander.Api.Data;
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
