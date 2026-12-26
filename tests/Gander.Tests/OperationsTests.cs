using System.Net;
using System.Net.Http.Json;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Gander.Tests;

public class OperationsTests
{
    [Fact]
    public async Task Health_depends_on_the_database()
    {
        await using var app = new GanderFactory();
        var client = app.CreateClient();
        Assert.Equal("ok", await client.GetStringAsync("/healthz"));
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE Settings RENAME TO Gone"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/healthz")).StatusCode);
    }

    private static async Task<int> CleanAsync(GanderFactory app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<Retention>().RunAsync(CancellationToken.None);
    }

    private static Task AgeAsync(GanderFactory app, int id, int days) => app.WithDbAsync(db =>
        db.Reviews.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.QueuedAt, DateTime.UtcNow.AddDays(-days))));

    private static async Task SendAsync(GanderFactory app, int number, string action = "opened") =>
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request",
            new { action, repository = app.GitHub.Repositories[0], pull_request = app.GitHub.Pulls[number] }))).EnsureSuccessStatusCode();

    private static Task<HttpResponseMessage> SetRetentionAsync(HttpClient admin, int? days) =>
        admin.PutAsJsonAsync("/api/settings", new { pollingEnabled = false, pollIntervalMinutes = 5, retentionDays = days });

    [Fact]
    public async Task Old_text_is_removed_and_the_numbers_stay()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync(r => r.BlockOn = Severity.Major);
        for (var i = 1; i <= 2; i++)
        {
            app.GitHub.AddPull(i);
            app.GitHub.Files[i] = [new GhFile("src/app.cs", "modified", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null)];
        }
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2, title: "Quoted secret"));
        await SendAsync(app, 1);
        await SendAsync(app, 2);
        await app.DrainAsync();
        // The second pull request is just as old, but was reviewed again recently.
        app.GitHub.AddPull(2, "sha2");
        await SendAsync(app, 2, "synchronize");
        await app.DrainAsync();
        await AgeAsync(app, 1, 40);
        await AgeAsync(app, 2, 40);

        Assert.Equal(0, await CleanAsync(app)); // Off by default.
        Assert.Equal(HttpStatusCode.BadRequest, (await SetRetentionAsync(admin, 29)).StatusCode);
        (await SetRetentionAsync(admin, 30)).EnsureSuccessStatusCode();
        Assert.Equal(1, await CleanAsync(app));
        Assert.Equal(0, await CleanAsync(app));

        var reviews = await app.DrainAsync();
        var (old, active) = (reviews[0], reviews[1]);
        Assert.Null(old.Summary);
        Assert.NotNull(old.TextRemovedAt);
        Assert.Equal(6, old.CostUsd!.Value, 6);
        var finding = Assert.Single(old.Findings);
        Assert.Equal(("Text removed", "", null, Severity.Major, "src/app.cs"), (finding.Title, finding.Body, finding.Suggestion, finding.Severity, finding.Path));
        Assert.Equal("Quoted secret", active.Findings[0].Title);

        // Changing the finding would replace the comment on GitHub with nothing.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/findings/{finding.Id}/state", new { state = "dismissed" })).StatusCode);
        Assert.Empty(app.GitHub.Edits);

        // A push after that starts over: everything is sent, and the forgotten finding neither blocks nor shows up.
        app.Ai.Requests.Clear();
        app.Ai.Reply = _ => Task.FromResult(FakeAi.Clean);
        app.GitHub.AddPull(1, "sha9");
        app.GitHub.Comparisons["sha1...sha9"] = [];
        await SendAsync(app, 1, "synchronize");
        var latest = (await app.DrainAsync()).Last();
        Assert.Equal((ReviewStatus.Completed, null, 1), (latest.Status, latest.SinceSha, latest.FilesReviewed));
        Assert.DoesNotContain("Text removed", Assert.Single(app.Ai.Requests).User);
        for (var i = 0; i < 100 && app.GitHub.Checks.All(c => c.Sha != "sha9" || c.Conclusion is null); i++) await Task.Delay(50);
        Assert.Equal("success", app.GitHub.Checks.Last(c => c.Sha == "sha9").Conclusion);
        Assert.Empty((await admin.GetFromJsonAsync<ReviewDetail>($"/api/reviews/{latest.Id}", GanderFactory.Json))!.EarlierFindings);
    }

    [Fact]
    public async Task A_backup_holds_the_database_and_its_keys()
    {
        await using var app = new GanderFactory();
        await app.CreateReadyAsync();
        var dir = Path.GetDirectoryName(await app.WithDbAsync(db => Task.FromResult(db.Database.GetDbConnection().DataSource)))!;
        using var archive = new MemoryStream();
        await Backup.WriteAsync(dir, archive);
        archive.Position = 0;
        var restored = Directory.CreateTempSubdirectory("gander-restore").FullName;
        await System.Formats.Tar.TarFile.ExtractToDirectoryAsync(new System.IO.Compression.GZipStream(archive, System.IO.Compression.CompressionMode.Decompress), restored, false);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(restored, "keys")));
        await using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={restored}/gander.db;Pooling=False"))
        {
            await db.OpenAsync();
            await using var command = db.CreateCommand();
            command.CommandText = "SELECT FullName FROM Repositories";
            Assert.Equal("acme/widgets", await command.ExecuteScalarAsync());
        }
        Assert.Empty(Directory.GetFiles(dir, "backup-*"));
        Directory.Delete(restored, true);
    }
}
