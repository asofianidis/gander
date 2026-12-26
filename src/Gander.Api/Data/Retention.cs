using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Data;

/// <summary>
/// Removes what reviews say about the code once they are old enough. The rows stay, because the dashboard counts them
/// and they are how Gander knows a pull request was reviewed. Also drops activity older than a year.
/// </summary>
public class Retention(GanderDb db)
{
    // Shorter would lose reactions, which are read for two weeks, and reviews of pull requests people are still working on.
    public const int MinDays = 30;
    private const string Removed = "Text removed";
    private const int BatchSize = 500;

    /// <returns>The number of reviews cleared.</returns>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var lastYear = DateTime.UtcNow.AddYears(-1);
        await db.AuditEntries.Where(a => a.At < lastYear).ExecuteDeleteAsync(ct);

        if (await db.Settings.Select(s => s.RetentionDays).SingleAsync(ct) is not { } days) return 0;
        var cutoff = DateTime.UtcNow.AddDays(-days);
        // Without this, SQLite leaves deleted text readable in the file until something else uses the space.
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA secure_delete=ON;", ct);

        for (var total = 0; ; )
        {
            // A pull request that is still being reviewed keeps all of its history, since new reviews build on it.
            var ids = await db.Reviews.Where(r => r.TextRemovedAt == null && r.CompletedAt != null && r.QueuedAt < cutoff
                    && !db.Reviews.Any(o => o.RepositoryId == r.RepositoryId && o.PrNumber == r.PrNumber && o.QueuedAt >= cutoff))
                .OrderBy(r => r.Id).Select(r => r.Id).Take(BatchSize).ToListAsync(ct);
            if (ids.Count == 0) return total;

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Findings.Where(f => ids.Contains(f.ReviewId)).ExecuteUpdateAsync(s => s
                .SetProperty(f => f.Title, Removed).SetProperty(f => f.Body, "").SetProperty(f => f.Suggestion, (string?)null), ct);
            await db.Reviews.Where(r => ids.Contains(r.Id)).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Summary, (string?)null).SetProperty(r => r.DroppedFindings, "").SetProperty(r => r.TextRemovedAt, DateTime.UtcNow), ct);
            await transaction.CommitAsync(ct);
            total += ids.Count;
        }
    }
}

public class RetentionWorker(IServiceScopeFactory scopes, ILogger<RetentionWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var count = await scope.ServiceProvider.GetRequiredService<Retention>().RunAsync(ct);
                if (count > 0) log.LogInformation("Removed the text of {Count} old reviews", count);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogError(e, "Removing old review text failed"); }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
