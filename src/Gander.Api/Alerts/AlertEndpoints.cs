using Gander.Api.Auth;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Alerts;

/// <param name="Service">Null turns alerts off.</param>
/// <param name="Url">Left empty to keep the saved address.</param>
public record AlertRequest(AlertService? Service, string? Url, bool OnCritical, bool OnFailure, bool OnBudget);

/// <param name="Error">Why the last message was not delivered. Null when it was.</param>
public record AlertDto(AlertService? Service, bool OnCritical, bool OnFailure, bool OnBudget, string? Error);

public static class AlertEndpoints
{
    public static void MapAlerts(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/alerts");

        // The address works like a password for the channel, so it is never sent back.
        group.MapGet("", async (GanderDb db) =>
        {
            var s = await db.Settings.AsNoTracking().SingleAsync();
            return new AlertDto(s.AlertService, s.AlertOnCritical, s.AlertOnFailure, s.AlertOnBudget, s.AlertError);
        });

        group.MapPut("", async (AlertRequest req, GanderDb db, SecretProtector secrets) =>
        {
            var s = await db.Settings.SingleAsync();
            var url = req.Url?.Trim();
            if (req.Service is null) s.EncryptedAlertUrl = null;
            else if (!string.IsNullOrEmpty(url))
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme != Uri.UriSchemeHttps)
                    throw new UserFacingException("The webhook address must start with https://.");
                s.EncryptedAlertUrl = secrets.Protect(url);
            }
            else if (s.EncryptedAlertUrl is null || s.AlertService != req.Service) throw new UserFacingException("Enter the webhook address.");

            (s.AlertService, s.AlertOnCritical, s.AlertOnFailure, s.AlertOnBudget, s.AlertError) = (req.Service, req.OnCritical, req.OnFailure, req.OnBudget, null);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).WithMetadata(new Audited("Changed alerts"));

        group.MapPost("/test", async (AlertSender alerts, CancellationToken ct) =>
        {
            await alerts.SendTestAsync(ct);
            return Results.NoContent();
        });
    }
}
