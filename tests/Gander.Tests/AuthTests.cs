using System.Net;
using System.Net.Http.Json;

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
        var id = (await created.Content.ReadFromJsonAsync<Gander.Api.Auth.UserDto>(GanderFactory.Json))!.Id;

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
}
