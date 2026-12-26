using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Gander.Api.Ai;
using Gander.Api.Alerts;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Gander.Tests;

public class AlertTests
{
    private const string Url = "https://hooks.slack.test/services/secret-part";

    private sealed class Channel : HttpMessageHandler
    {
        public ConcurrentQueue<(string Url, string Body)> Sent { get; } = new();
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Enqueue((request.RequestUri!.ToString(), await request.Content!.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(Status);
        }

        public List<string> Texts => Sent.Select(m => JsonDocument.Parse(m.Body).RootElement.GetProperty("text").GetString()!).ToList();
    }

    private static async Task<(GanderFactory App, Channel Channel, HttpClient Admin)> ReadyAsync(double? budget = null)
    {
        var channel = new Channel();
        var app = new GanderFactory { Overrides = s => s.AddHttpClient<AlertSender>().ConfigurePrimaryHttpMessageHandler(() => channel) };
        var admin = await app.CreateReadyAsync();
        await SaveAsync(admin, "slack", Url);
        if (budget is not null) await SetBudgetAsync(admin, budget);
        for (var i = 1; i <= 3; i++)
        {
            app.GitHub.AddPull(i);
            app.GitHub.Files[i] = [new GhFile("src/app.cs", "modified", 1, 0, "@@ -1,1 +1,2 @@\n a\n+b", null)];
        }
        return (app, channel, admin);
    }

    private static async Task SaveAsync(HttpClient admin, string? service, string? url = null, bool on = true) =>
        (await admin.PutAsJsonAsync("/api/alerts", new { service, url, onCritical = on, onFailure = on, onBudget = on })).EnsureSuccessStatusCode();

    private static async Task SetBudgetAsync(HttpClient admin, double? usd) =>
        (await admin.PutAsJsonAsync("/api/settings", new { pollingEnabled = false, pollIntervalMinutes = 5, monthlyBudgetUsd = usd })).EnsureSuccessStatusCode();

    private static async Task ReviewAsync(GanderFactory app, HttpClient admin, int number, bool dryRun = false)
    {
        (await admin.PostAsJsonAsync("/api/reviews", new { repositoryId = 1, prNumber = number, dryRun })).EnsureSuccessStatusCode();
        await app.DrainAsync();
    }

    /// <summary>Alerts go out just after a review is saved as finished.</summary>
    private static async Task WaitForAsync(Channel channel, int count)
    {
        for (var i = 0; i < 100 && channel.Sent.Count < count; i++) await Task.Delay(50);
        await Task.Delay(200);
        Assert.Equal(count, channel.Sent.Count);
    }

    [Fact]
    public async Task Critical_findings_are_sent_without_letting_titles_ping_people()
    {
        var (app, channel, admin) = await ReadyAsync();
        await using var _ = app;
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2, "critical", title: "<!channel> & more"));
        await ReviewAsync(app, admin, 1, dryRun: true);
        await ReviewAsync(app, admin, 1);
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2));
        await ReviewAsync(app, admin, 2);
        await WaitForAsync(channel, 1);
        Assert.Equal(Url, channel.Sent.Single().Url);
        Assert.Equal("*1 critical finding in acme/widgets #1*\nPR 1\n• &lt;!channel&gt; &amp; more (src/app.cs:2)\n<https://github.com/acme/widgets/pull/1|Open>", channel.Texts.Single());
    }

    [Fact]
    public async Task An_outage_is_reported_once_until_something_works_again()
    {
        var (app, channel, admin) = await ReadyAsync();
        await using var _ = app;
        app.Ai.Reply = _ => throw new AiException("Out of quota.");
        await ReviewAsync(app, admin, 1);
        await WaitForAsync(channel, 1);
        await ReviewAsync(app, admin, 2);
        await WaitForAsync(channel, 1);
        Assert.Contains("Could not review acme/widgets #1*\nPR 1\nOut of quota.", channel.Texts.Single());

        app.Ai.Reply = _ => Task.FromResult(FakeAi.Clean);
        await ReviewAsync(app, admin, 2);
        app.Ai.Reply = _ => throw new AiException("Out of quota.");
        await ReviewAsync(app, admin, 3);
        await WaitForAsync(channel, 2);
    }

    [Fact]
    public async Task Budget_is_reported_at_80_percent_and_when_used_up()
    {
        var (app, channel, admin) = await ReadyAsync(budget: 14); // Each review costs $6.
        await using var _ = app;
        await ReviewAsync(app, admin, 1);
        await WaitForAsync(channel, 0);
        await ReviewAsync(app, admin, 2);
        await WaitForAsync(channel, 1);
        Assert.Contains("80% of Gander's monthly budget is used*\n$12.00 of $14.00", channel.Texts[0]);
        await ReviewAsync(app, admin, 3);
        await WaitForAsync(channel, 2);
        Assert.Contains("budget is used up", channel.Texts[1]);

        // A review that is skipped for lack of budget does not say it again.
        (await app.CreateClient().SendAsync(FakeGitHub.Webhook("pull_request",
            new { action = "opened", repository = app.GitHub.Repositories[0], pull_request = app.GitHub.AddPull(4) }))).EnsureSuccessStatusCode();
        Assert.Equal(ReviewStatus.Skipped, (await app.DrainAsync()).Last().Status);
        await WaitForAsync(channel, 2);

        await SetBudgetAsync(admin, 25);
        await ReviewAsync(app, admin, 1);
        await WaitForAsync(channel, 3);
        Assert.Contains("$24.00 of $25.00", channel.Texts[2]);
    }

    [Fact]
    public async Task A_budget_alert_that_was_not_delivered_is_tried_again()
    {
        var (app, channel, admin) = await ReadyAsync(budget: 7);
        await using var _ = app;
        channel.Status = HttpStatusCode.NotFound;
        await ReviewAsync(app, admin, 1);
        await WaitForAsync(channel, 1);
        Assert.Equal("Slack did not accept the message (404). Check the webhook address.", (await admin.GetFromJsonAsync<AlertDto>("/api/alerts", GanderFactory.Json))!.Error);
        channel.Status = HttpStatusCode.OK;
        await ReviewAsync(app, admin, 2);
        await WaitForAsync(channel, 2);
        Assert.Null((await admin.GetFromJsonAsync<AlertDto>("/api/alerts", GanderFactory.Json))!.Error);
    }

    [Fact]
    public async Task The_address_is_checked_kept_secret_and_removed_when_turned_off()
    {
        var (app, channel, admin) = await ReadyAsync();
        await using var _ = app;
        Assert.DoesNotContain("secret-part", await admin.GetStringAsync("/api/alerts"));
        Assert.DoesNotContain("secret-part", await app.WithDbAsync(db => db.Settings.Select(s => s.EncryptedAlertUrl!).SingleAsync()));

        await SaveAsync(admin, "slack"); // Keeps the address.
        (await admin.PostAsync("/api/alerts/test", null)).EnsureSuccessStatusCode();
        Assert.Contains("This is a test.", channel.Texts.Single());
        channel.Status = HttpStatusCode.Redirect;
        Assert.Equal(HttpStatusCode.BadGateway, (await admin.PostAsync("/api/alerts/test", null)).StatusCode);

        foreach (var body in new object[] { new { service = "slack", url = "http://hooks.slack.test/x" }, new { service = "slack", url = "nope" }, new { service = "teams" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/alerts", body)).StatusCode);

        await SaveAsync(admin, null);
        Assert.Null(await app.WithDbAsync(db => db.Settings.Select(s => s.EncryptedAlertUrl).SingleAsync()));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/alerts/test", null)).StatusCode);
    }

    [Fact]
    public async Task Nothing_is_sent_for_kinds_that_are_turned_off()
    {
        var (app, channel, admin) = await ReadyAsync(budget: 7);
        await using var _ = app;
        await SaveAsync(admin, "slack", on: false);
        app.Ai.Reply = _ => Task.FromResult(FakeAi.WithFinding(2, "critical"));
        await ReviewAsync(app, admin, 1);
        await WaitForAsync(channel, 0);
    }

    [Fact]
    public void Teams_gets_a_card_that_shows_text_as_it_is()
    {
        var json = JsonSerializer.SerializeToElement(AlertMessage.For(AlertService.Teams, new Alert("Title", ["[click](https://evil.test)"], "https://gander.test/reviews/1")));
        Assert.Equal("message", json.GetProperty("type").GetString());
        var attachment = json.GetProperty("attachments")[0];
        Assert.Equal("application/vnd.microsoft.card.adaptive", attachment.GetProperty("contentType").GetString());
        var card = attachment.GetProperty("content");
        Assert.All(card.GetProperty("body").EnumerateArray(), b => Assert.Equal("RichTextBlock", b.GetProperty("type").GetString()));
        Assert.Equal("[click](https://evil.test)", card.GetProperty("body")[1].GetProperty("inlines")[0].GetProperty("text").GetString());
        Assert.Equal("https://gander.test/reviews/1", card.GetProperty("actions")[0].GetProperty("url").GetString());
    }
}
