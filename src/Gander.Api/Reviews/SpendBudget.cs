using Gander.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>Compares estimated spend this calendar month (UTC) with the limit in the settings.</summary>
public class SpendBudget(GanderDb db)
{
    public const string UsedUp = "The monthly budget is used up. Raise it in Settings, or wait for next month.";

    public async Task<double> SpentAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return await db.Reviews.Where(r => r.QueuedAt >= month).SumAsync(r => r.CostUsd ?? 0, ct);
    }

    public async Task<bool> IsUsedUpAsync(CancellationToken ct) =>
        await db.Settings.Select(s => s.MonthlyBudgetUsd).SingleAsync(ct) is { } limit && await SpentAsync(ct) >= limit;
}
