using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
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
    public Dictionary<string, string> Settings { get; init; } = [];
    public Action<IServiceCollection>? Overrides { get; init; }
    public FakeGitHub GitHub { get; } = new();
    public FakeAi Ai { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("DataDir", _dir);
        builder.UseSetting("RetryDelaySeconds", "0");
        if (SetupToken is not null) builder.UseSetting("SetupToken", SetupToken);
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);
        builder.ConfigureServices(services =>
        {
            Overrides?.Invoke(services);
            services.AddHttpClient<GitHubClient>().ConfigurePrimaryHttpMessageHandler(() => new FakeGitHub.Handler(GitHub));
            services.AddSingleton<IAiClientFactory>(Ai);
        });
    }

    /// <summary>Connects the fake app, which has one installation with one repository.</summary>
    public async Task ConnectGitHubAsync(HttpClient admin) =>
        (await admin.PostAsJsonAsync("/api/github/apps",
            new { appId = 1, privateKey = FakeGitHub.PrivateKey, webhookSecret = FakeGitHub.WebhookSecret })).EnsureSuccessStatusCode();

    /// <summary>Connects one of <see cref="FakeGitHub.OtherApps"/>.</summary>
    public static Task<HttpResponseMessage> ConnectOtherAppAsync(HttpClient admin, long appId, string? webhookSecret) =>
        admin.PostAsJsonAsync("/api/github/apps", new { appId, privateKey = FakeGitHub.PrivateKey, webhookSecret });

    public async Task<HttpClient> CreateAdminAsync()
    {
        var client = CreateClient();
        (await client.PostAsJsonAsync("/api/auth/setup", new { email = Email, name = "Admin", password = Password }))
            .EnsureSuccessStatusCode();
        return client;
    }

    /// <summary>Signs in, connects GitHub, adds a provider and turns the repository on.</summary>
    public async Task<HttpClient> CreateReadyAsync(Action<Repository>? configure = null)
    {
        var admin = await CreateAdminAsync();
        await ConnectGitHubAsync(admin);
        (await admin.PostAsJsonAsync("/api/providers",
            new { name = "Claude", kind = "anthropic", defaultModel = "claude-opus-5-6", secret = "k" })).EnsureSuccessStatusCode();
        await WithDbAsync(async db =>
        {
            var repo = db.Repositories.Single();
            (repo.Enabled, repo.EnabledAt) = (true, DateTime.UtcNow.AddHours(-1));
            configure?.Invoke(repo);
            return await db.SaveChangesAsync();
        });
        return admin;
    }

    /// <summary>Waits for the queue to drain and returns every review, oldest first.</summary>
    public async Task<List<Review>> DrainAsync()
    {
        for (var i = 0; i < 200; i++)
        {
            if (!await WithDbAsync(db => db.Reviews.AnyAsync(r => r.Status == ReviewStatus.Queued || r.Status == ReviewStatus.Running)))
                return await WithDbAsync(db => db.Reviews.Include(r => r.Findings).OrderBy(r => r.Id).ToListAsync());
            await Task.Delay(50);
        }
        throw new TimeoutException("Reviews did not finish.");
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
