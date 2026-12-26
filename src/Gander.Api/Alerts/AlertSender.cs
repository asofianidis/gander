using System.Security.Cryptography;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Alerts;

/// <param name="Url">Where to read more.</param>
public record Alert(string Title, List<string> Lines, string? Url);

/// <summary>Tells a Slack or Teams channel about things somebody should look at. Never fails a review.</summary>
public class AlertSender(GanderDb db, HttpClient http, SecretProtector secrets, SpendBudget budget, ILogger<AlertSender> log)
{
    private const int MaxListed = 5;
    private const int WarnAtPercent = 80;

    public async Task ReviewFinishedAsync(Review review, CancellationToken ct)
    {
        await CheckBudgetAsync(review.Repository, ct);
        // Whoever tries out a prompt is already looking at the result.
        if (review.DryRun) return;
        var settings = await SettingsAsync(ct);
        var pull = $"{review.Repository.FullName} #{review.PrNumber}";
        var url = settings.PublicUrl is null ? review.PrUrl : $"{settings.PublicUrl}/reviews/{review.Id}";

        var critical = review.Status == ReviewStatus.Completed ? review.Findings.Where(f => f.Severity == Severity.Critical).ToList() : [];
        if (settings.AlertOnCritical && critical.Count > 0)
        {
            var lines = critical.Take(MaxListed).Select(f => $"• {f.Title} ({f.Path}{(f.Line is null ? "" : $":{f.Line}")})").Prepend(review.PrTitle).ToList();
            if (critical.Count > MaxListed) lines.Add($"and {critical.Count - MaxListed} more");
            await TrySendAsync(settings, new Alert($"{critical.Count} critical finding{(critical.Count == 1 ? "" : "s")} in {pull}", lines, url), ct);
        }

        if (settings.AlertOnFailure && review.Status == ReviewStatus.Failed)
        {
            // One outage fails every review until it is over. The first alert already said so.
            var last = await db.Reviews.Where(r => r.Id != review.Id && !r.DryRun && r.CompletedAt != null && (r.Status == ReviewStatus.Completed || r.Status == ReviewStatus.Failed))
                .OrderByDescending(r => r.CompletedAt).Select(r => new { r.Status, r.Error }).FirstOrDefaultAsync(ct);
            if (last?.Status == ReviewStatus.Failed && last.Error == review.Error) return;
            await TrySendAsync(settings, new Alert($"Could not review {pull}", [review.PrTitle, review.Error ?? ""], url), ct);
        }
    }

    /// <summary>Warns once a month when a budget is nearly used up, and once more when it is.</summary>
    public async Task CheckBudgetAsync(Repository repo, CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        if (settings is not { AlertService: not null, AlertOnBudget: true }) return;
        await CheckAsync(settings.MonthlyBudgetUsd, null, "Gander's monthly budget", "settings",
            (old, mark) => db.Settings.Where(s => s.LastBudgetAlert == old).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastBudgetAlert, mark), ct), settings.LastBudgetAlert);
        var own = await db.Repositories.AsNoTracking().SingleAsync(r => r.Id == repo.Id, ct);
        await CheckAsync(own.MonthlyBudgetUsd, own.Id, $"The monthly budget of {own.FullName}", $"repositories/{own.Id}",
            (old, mark) => db.Repositories.Where(r => r.Id == own.Id && r.LastBudgetAlert == old).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastBudgetAlert, mark), ct), own.LastBudgetAlert);

        async Task CheckAsync(double? budgeted, int? repositoryId, string name, string page, Func<string?, string?, Task<int>> replaceAsync, string? last)
        {
            if (budgeted is not { } limit) return;
            var spent = await budget.SpentAsync(ct, repositoryId);
            var percent = spent >= limit ? 100 : spent >= limit * WarnAtPercent / 100 ? WarnAtPercent : 0;
            var month = $"{DateTime.UtcNow:yyyy-MM}";
            var mark = $"{month} {percent}";
            if (percent == 0 || last == mark || last == $"{month} 100") return;
            // Claimed before sending, so reviews that finish together do not both send it.
            if (await replaceAsync(last, mark) == 0) return;

            var amounts = FormattableString.Invariant($"${spent:0.00} of ${limit:0.00} spent this month.");
            var sent = await TrySendAsync(settings, new Alert(
                percent == 100 ? $"{name} is used up" : $"{name} is {percent}% used",
                [amounts, percent == 100 ? "Reviews have stopped until next month, or until an admin raises the budget." : "Reviews stop when it runs out."],
                settings.PublicUrl is null ? null : $"{settings.PublicUrl}/{page}"), ct);
            if (!sent) await replaceAsync(mark, null);
        }
    }

    /// <exception cref="UserFacingException">The message could not be delivered.</exception>
    public async Task SendTestAsync(CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        if (settings.AlertService is null) throw new UserFacingException("Save a webhook address first.");
        if (!await TrySendAsync(settings, new Alert("Gander can post here", ["This is a test."], settings.PublicUrl), ct))
            throw new UserFacingException((await SettingsAsync(ct)).AlertError!, 502);
    }

    private Task<InstanceSettings> SettingsAsync(CancellationToken ct) => db.Settings.AsNoTracking().SingleAsync(ct);

    private async Task<bool> TrySendAsync(InstanceSettings settings, Alert alert, CancellationToken ct)
    {
        if (settings is not { AlertService: { } service, EncryptedAlertUrl: { } encrypted }) return false;
        string? error;
        try
        {
            using var response = await http.PostAsJsonAsync(secrets.Unprotect(encrypted), AlertMessage.For(service, alert), ct);
            error = response.IsSuccessStatusCode ? null : $"{service} did not accept the message ({(int)response.StatusCode}). Check the webhook address.";
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException)
        {
            error = $"Could not reach {service}.";
        }
        catch (CryptographicException)
        {
            error = "The saved webhook address cannot be read. Enter it again.";
        }
        if (error is not null) log.LogWarning("Alert not delivered: {Error}", error);
        await db.Settings.ExecuteUpdateAsync(s => s.SetProperty(x => x.AlertError, error), CancellationToken.None);
        return error is null;
    }
}
