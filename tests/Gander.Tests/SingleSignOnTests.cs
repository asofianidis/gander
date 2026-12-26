using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Gander.Api.Auth;
using Gander.Api.Data;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Gander.Tests;

public class SingleSignOnTests
{
    private const string Issuer = "https://id.example.com";
    private static readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "k" };

    /// <summary>Answers the token request with an ID token for whoever the test says is signing in.</summary>
    private class Provider : HttpMessageHandler
    {
        public Dictionary<string, object> Claims { get; set; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer, Audience = "gander", Expires = DateTime.UtcNow.AddMinutes(5), Claims = Claims,
                SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.RsaSha256),
            });
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new { access_token = "a", token_type = "Bearer", id_token = token }) });
        }
    }

    private static GanderFactory Create(Provider provider, string domains = "") => new()
    {
        Settings = new() { ["Oidc:Authority"] = Issuer, ["Oidc:ClientId"] = "gander", ["Oidc:ClientSecret"] = "s", ["Oidc:Name"] = "Okta", ["Oidc:AllowedDomains"] = domains },
        Overrides = services => services.PostConfigure<OpenIdConnectOptions>(SingleSignOn.Scheme, o =>
        {
            o.Backchannel = new HttpClient(provider);
            var configuration = new OpenIdConnectConfiguration { Issuer = Issuer, AuthorizationEndpoint = $"{Issuer}/authorize", TokenEndpoint = $"{Issuer}/token" };
            configuration.SigningKeys.Add(Key);
            o.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
        }),
    };

    /// <summary>Goes through the whole redirect flow and returns where the browser ends up.</summary>
    private static async Task<(HttpClient Client, string Location)> SignInAsync(GanderFactory app, Provider provider, string email, bool verified)
    {
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var start = await client.GetAsync("/api/auth/oidc");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        var query = QueryHelpers.ParseQuery(start.Headers.Location!.Query);
        Assert.Equal("http://localhost/api/auth/oidc/callback", query["redirect_uri"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        provider.Claims = new() { ["sub"] = "1", ["email"] = email, ["email_verified"] = verified, ["name"] = "Sam", ["nonce"] = query["nonce"].ToString() };
        var back = await client.GetAsync($"/api/auth/oidc/callback?code=c&state={Uri.EscapeDataString(query["state"]!)}");
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        return (client, back.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Existing_accounts_are_matched_by_verified_email()
    {
        var provider = new Provider();
        await using var app = Create(provider);
        await app.CreateAdminAsync();
        Assert.Equal("Okta", (await app.CreateClient().GetFromJsonAsync<JsonElement>("/api/auth/status")).GetProperty("singleSignOn").GetString());

        var (client, location) = await SignInAsync(app, provider, "Admin@Example.com", verified: true);
        Assert.Equal("/", location);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/users")).StatusCode);

        (client, location) = await SignInAsync(app, provider, GanderFactory.Email, verified: false);
        Assert.Contains("not%20verified", location);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/users")).StatusCode);

        (_, location) = await SignInAsync(app, provider, "stranger@example.com", verified: true);
        Assert.Contains("no%20account", location);
    }

    [Fact]
    public async Task People_from_allowed_domains_get_a_member_account()
    {
        var provider = new Provider();
        await using var app = Create(provider, "other.com, corp.com");
        var (_, location) = await SignInAsync(app, provider, "sam@corp.com", verified: true);
        Assert.Contains("admin%20account%20first", location);

        await app.CreateAdminAsync();
        (_, location) = await SignInAsync(app, provider, "sam@evil-corp.com", verified: true);
        Assert.Contains("no%20account", location);
        var (client, _) = await SignInAsync(app, provider, "sam@corp.com", verified: true);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/users")).StatusCode);
        var user = await app.WithDbAsync(db => db.Users.SingleAsync(u => u.Email == "sam@corp.com"));
        Assert.Equal((UserRole.Member, false, "Sam"), (user.Role, user.CanReview, user.Name));
    }

    [Fact]
    public async Task Off_unless_configured()
    {
        await using var app = new GanderFactory();
        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync("/api/auth/oidc")).StatusCode);
    }

    [Theory]
    [InlineData("https://sso.test", HttpStatusCode.Forbidden)]
    [InlineData("", HttpStatusCode.OK)] // Without a provider, nobody could get in.
    public async Task Passwords_can_be_turned_off_when_there_is_a_provider(string authority, HttpStatusCode expected)
    {
        await using var app = new GanderFactory { Settings = new() { ["Oidc:Authority"] = authority, ["Oidc:ClientId"] = "gander", ["Oidc:ClientSecret"] = "s", ["Oidc:DisablePasswords"] = "true" } };
        var admin = await app.CreateAdminAsync();
        Assert.Equal(expected, (await app.CreateClient().PostAsJsonAsync("/api/auth/login", new { email = GanderFactory.Email, password = GanderFactory.Password })).StatusCode);
        var added = await admin.PostAsJsonAsync("/api/users", new { email = "b@example.com", name = "B", role = "member" });
        Assert.Equal(expected == HttpStatusCode.OK ? HttpStatusCode.BadRequest : HttpStatusCode.OK, added.StatusCode);
    }
}
