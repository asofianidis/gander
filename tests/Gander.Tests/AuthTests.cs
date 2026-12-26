using System.Net;
using System.Net.Http.Json;
using Gander.Api.Auth;
using Gander.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Gander.Tests;

public class AuthTests
{
    [Fact]
    public async Task Setup_creates_one_admin_and_then_closes()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/users")).StatusCode);

        var second = await app.CreateClient().PostAsJsonAsync("/api/auth/setup",
            new { email = "intruder@example.com", name = "X", password = "another-password" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Setup_requires_the_token_when_configured()
    {
        await using var app = new GanderFactory { SetupToken = "s3cret" };
        var client = app.CreateClient();
        var body = new { email = GanderFactory.Email, name = "Admin", password = GanderFactory.Password };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/auth/setup", body)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/setup",
            new { body.email, body.name, body.password, setupToken = "s3cret" })).StatusCode);
    }

    [Fact]
    public async Task Anonymous_requests_are_rejected()
    {
        await using var app = new GanderFactory();
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task Members_can_read_but_not_write_and_lose_access_when_deleted()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        var created = await admin.PostAsJsonAsync("/api/users",
            new { email = "Member@Example.com", name = "Member", password = "member-password", role = "member" });
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<UserDto>(GanderFactory.Json))!.Id;

        var member = app.CreateClient();
        (await member.PostAsJsonAsync("/api/auth/login", new { email = "member@example.com", password = "member-password" }))
            .EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/users/1")).StatusCode);

        (await admin.DeleteAsync($"/api/users/{id}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task Changing_password_signs_out_other_sessions()
    {
        await using var app = new GanderFactory();
        var first = await app.CreateAdminAsync();
        var second = app.CreateClient();
        (await second.PostAsJsonAsync("/api/auth/login", new { email = GanderFactory.Email, password = GanderFactory.Password }))
            .EnsureSuccessStatusCode();

        (await first.PostAsJsonAsync("/api/auth/password",
            new { currentPassword = GanderFactory.Password, newPassword = "a-brand-new-password" })).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task Login_attempts_are_rate_limited()
    {
        await using var app = new GanderFactory();
        var client = app.CreateClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++)
            statuses.Add((await client.PostAsJsonAsync("/api/auth/login", new { email = "a@b.co", password = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, statuses[0]);
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }

    private static async Task<(HttpClient Client, int Id)> AddMemberAsync(GanderFactory app, HttpClient admin)
    {
        var created = await admin.PostAsJsonAsync("/api/users", new { email = "m@example.com", name = "M", password = "member-password", role = "member" });
        var id = (await created.Content.ReadFromJsonAsync<UserDto>(GanderFactory.Json))!.Id;
        return (await SignInAsync(app, "member-password"), id);
    }

    private static async Task<HttpClient> SignInAsync(GanderFactory app, string password)
    {
        var client = app.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { email = "m@example.com", password })).EnsureSuccessStatusCode();
        return client;
    }

    [Fact]
    public async Task Members_can_be_allowed_to_run_reviews_but_nothing_else()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateReadyAsync();
        app.GitHub.AddPull(1);
        var (member, id) = await AddMemberAsync(app, admin);
        var review = new { repositoryId = 1, prNumber = 1, dryRun = true };
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/reviews", review)).StatusCode);
        (await admin.PutAsJsonAsync($"/api/users/{id}", new { role = "member", canReview = true })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await member.PostAsJsonAsync("/api/reviews", review)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/prompts/1")).StatusCode);
        await app.DrainAsync();
    }

    [Fact]
    public async Task Members_only_see_the_repositories_they_are_given()
    {
        await using var app = new GanderFactory();
        app.GitHub.Repositories.Add(new Gander.Api.GitHub.GhRepository(101, "acme/secret", true, "main"));
        var admin = await app.CreateAdminAsync();
        await app.ConnectGitHubAsync(admin);
        var (member, id) = await AddMemberAsync(app, admin);
        await app.WithDbAsync(async db =>
        {
            foreach (var repo in db.Repositories.ToList())
                db.Reviews.Add(new Review
                {
                    RepositoryId = repo.Id, PrNumber = 1, PrTitle = repo.FullName, PrAuthor = "a", PrUrl = "u", HeadSha = "s", Status = ReviewStatus.Completed,
                    Findings = [new Finding { Path = "p", Title = "t", Body = "b" }],
                });
            return await db.SaveChangesAsync();
        });
        var (widgets, secret) = await app.WithDbAsync(async db => (await db.Repositories.SingleAsync(r => r.FullName == "acme/widgets"), await db.Repositories.SingleAsync(r => r.FullName == "acme/secret")));
        var hidden = await app.WithDbAsync(db => db.Reviews.Include(r => r.Findings).SingleAsync(r => r.RepositoryId == secret.Id));
        async Task<int> CountAsync(string url, string property) =>
            (await member.GetFromJsonAsync<System.Text.Json.JsonElement>(url)) is var json && property == "" ? json.GetArrayLength() : json.GetProperty(property).GetInt32();

        Assert.Equal(2, await CountAsync("/api/repositories", ""));
        (await admin.PutAsJsonAsync($"/api/users/{id}", new { role = "member", canReview = true, repositoryIds = new[] { widgets.Id } })).EnsureSuccessStatusCode();

        Assert.Equal(1, await CountAsync("/api/repositories", ""));
        Assert.Equal(1, await CountAsync("/api/reviews", "total"));
        Assert.Equal(1, (await member.GetFromJsonAsync<Gander.Api.Analytics.AnalyticsReport>("/api/analytics", GanderFactory.Json))!.Current.Reviews);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/repositories/{secret.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/reviews/{hidden.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.PostAsync($"/api/reviews/{hidden.Id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.PostAsJsonAsync("/api/reviews", new { repositoryId = secret.Id, prNumber = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.PutAsJsonAsync($"/api/findings/{hidden.Findings[0].Id}/state", new { state = "fixed" })).StatusCode);
        Assert.Equal(2, (await admin.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/repositories")).GetArrayLength());
    }

    [Fact]
    public async Task Admins_can_change_roles_and_reset_passwords_for_others()
    {
        await using var app = new GanderFactory();
        var admin = await app.CreateAdminAsync();
        var (member, id) = await AddMemberAsync(app, admin);
        (await admin.PostAsJsonAsync($"/api/users/{id}/password", new { password = "issued-by-admin" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/users")).StatusCode);

        (await admin.PutAsJsonAsync($"/api/users/{id}", new { role = "admin", canReview = false })).EnsureSuccessStatusCode();
        var promoted = await SignInAsync(app, "issued-by-admin");
        Assert.Equal(HttpStatusCode.OK, (await promoted.PostAsJsonAsync("/api/prompts", new { name = "x", content = "y" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await promoted.PutAsJsonAsync($"/api/users/{id}", new { role = "member" })).StatusCode);

        var reset = await AuthEndpoints.ResetPasswordAsync(app.Services, "M@example.com");
        await SignInAsync(app, reset!);
        Assert.Null(await AuthEndpoints.ResetPasswordAsync(app.Services, "nobody@example.com"));
    }
}
