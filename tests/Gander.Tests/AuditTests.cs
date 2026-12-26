using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Microsoft.EntityFrameworkCore;

namespace Gander.Tests;

public class AuditTests
{
    private static async Task<HttpClient> MemberAsync(GanderFactory app, HttpClient admin, int[]? repositories)
    {
        var created = await admin.PostAsJsonAsync("/api/users", new { email = "m@example.com", name = "Mo", password = "member-password", role = "member" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        (await admin.PutAsJsonAsync($"/api/users/{id}", new { role = "member", canReview = true, repositoryIds = repositories })).EnsureSuccessStatusCode();
        var member = app.CreateClient();
        (await member.PostAsJsonAsync("/api/auth/login", new { email = "m@example.com", password = "member-password" })).EnsureSuccessStatusCode();
        return member;
    }

    [Fact]
    public async Task Changes_are_logged_with_who_made_them()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        var member = await MemberAsync(app, admin, null);
        var settings = (await admin.GetFromJsonAsync<JsonElement>("/api/repositories/1")).GetProperty("settings");
        (await admin.PutAsJsonAsync("/api/repositories/1", settings)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings", new { pollIntervalMinutes = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/users/1")).StatusCode);
        (await admin.DeleteAsync("/api/users/2")).EnsureSuccessStatusCode();

        var items = (await admin.GetFromJsonAsync<JsonElement>("/api/audit")).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("what").GetString()).ToList();
        Assert.Equal(["Removed m@example.com", "Changed the settings of acme/widgets", "Changed what m@example.com may do", "Added a person", "Added an AI provider", "Connected a GitHub App"], items);
        Assert.All(await app.WithDbAsync(db => db.AuditEntries.ToListAsync()), a => Assert.Equal(GanderFactory.Email, a.Who));
    }

    [Fact]
    public async Task Members_only_see_what_concerns_them()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        (await admin.PostAsJsonAsync("/api/providers", new { name = "Local", kind = "openAI", defaultModel = "m", baseUrl = "http://internal.test" })).EnsureSuccessStatusCode();
        var member = await MemberAsync(app, admin, []);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/audit")).StatusCode);
        Assert.Equal("m@example.com", Assert.Single((await member.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray()).GetProperty("email").GetString());
        Assert.Empty((await member.GetFromJsonAsync<JsonElement>("/api/github")).GetProperty("installations").EnumerateArray());
        Assert.DoesNotContain("internal.test", await member.GetStringAsync("/api/providers"));
        Assert.Contains("internal.test", await admin.GetStringAsync("/api/providers"));
    }

    [Fact]
    public async Task Reviews_name_who_asked_for_them()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        app.GitHub.AddPull(1);
        app.GitHub.Files[1] = [new GhFile("a.cs", "added", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null)];
        (await admin.PostAsJsonAsync("/api/reviews", new { repositoryId = 1, prNumber = 1, dryRun = true })).EnsureSuccessStatusCode();
        Assert.Equal("Admin", Assert.Single(await app.DrainAsync()).RequestedBy);
    }
}
