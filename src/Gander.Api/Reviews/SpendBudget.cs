using Gander.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>Compares estimated spend this calendar month (UTC) with the limits in the settings, for everything and per repository.</summary>
public class SpendBudget(GanderDb db)
{
    public const string UsedUp = "The monthly budget is used up. Raise it in Settings, or wait for next month.";
    public const string RepositoryUsedUp = "This repository's monthly budget is used up. Raise it in the repository's settings, or wait for next month.";

    /// <param name="repositoryId">Null adds up every repository.</param>
    public async Task<double> SpentAsync(CancellationToken ct, int? repositoryId = null)
    {
        var now = DateTime.UtcNow;
        var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return await db.Reviews.Where(r => r.QueuedAt >= month && (repositoryId == null || r.RepositoryId == repositoryId)).SumAsync(r => r.CostUsd ?? 0, ct);
    }

    /// <returns>Why nothing more may be spent on a repository, or null while there is room.</returns>
    public async Task<string?> UsedUpAsync(int repositoryId, CancellationToken ct)
    {
        if (await db.Settings.Select(s => s.MonthlyBudgetUsd).SingleAsync(ct) is { } limit && await SpentAsync(ct) >= limit) return UsedUp;
        return await db.Repositories.Where(r => r.Id == repositoryId).Select(r => r.MonthlyBudgetUsd).SingleAsync(ct) is { } own
            && await SpentAsync(ct, repositoryId) >= own ? RepositoryUsedUp : null;
    }
}
