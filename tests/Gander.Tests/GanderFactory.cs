using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Gander.Tests;

/// <summary>Runs the real app against a throwaway data directory.</summary>
public class GanderFactory : WebApplicationFactory<Program>
{
    public const string Email = "admin@example.com";
    public const string Password = "correct-horse-battery";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _dir = Directory.CreateTempSubdirectory("gander-tests").FullName;
    public string? SetupToken { get; init; }
    public FakeGitHub GitHub { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("DataDir", _dir);
        if (SetupToken is not null) builder.UseSetting("SetupToken", SetupToken);
        builder.ConfigureServices(services =>
            services.AddHttpClient<GitHubClient>().ConfigurePrimaryHttpMessageHandler(() => new FakeGitHub.Handler(GitHub)));
    }

    /// <summary>Connects the fake app, which has one installation with one repository.</summary>
    public async Task ConnectGitHubAsync(HttpClient admin) =>
        (await admin.PostAsJsonAsync("/api/github/app",
            new { appId = 1, privateKey = FakeGitHub.PrivateKey, webhookSecret = FakeGitHub.WebhookSecret })).EnsureSuccessStatusCode();

    public async Task<HttpClient> CreateAdminAsync()
    {
        var client = CreateClient();
        (await client.PostAsJsonAsync("/api/auth/setup", new { email = Email, name = "Admin", password = Password }))
            .EnsureSuccessStatusCode();
        return client;
    }

    public async Task<T> WithDbAsync<T>(Func<GanderDb, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<GanderDb>());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
