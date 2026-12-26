using Gander.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>Takes reviews off the queue, a few at a time.</summary>
public class ReviewWorker(IServiceScopeFactory scopes, ReviewSignal signal, IConfiguration config, ILogger<ReviewWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await RequeueInterruptedAsync();
        var workers = Math.Clamp(config.GetValue("MaxConcurrentReviews", 2), 1, 32);
        await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => WorkAsync(ct)));
    }

    private async Task WorkAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (await ClaimAsync(ct) is not { } id)
                {
                    await signal.WaitAsync(TimeSpan.FromSeconds(10), ct);
                    continue;
                }

                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ReviewRunner>().RunAsync(id, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Anything still running is requeued on the next start.
            }
            catch (Exception e)
            {
                log.LogError(e, "Review worker error");
                await Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None);
            }
        }
    }

    private async Task<int?> ClaimAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GanderDb>();
        while (true)
        {
            var now = DateTime.UtcNow;
            var id = await db.Reviews.Where(r => r.Status == ReviewStatus.Queued && (r.NextAttemptAt == null || r.NextAttemptAt <= now))
                // Comparisons can wait. People with an open pull request should not have to.
                .OrderBy(r => r.ComparisonId != null).ThenBy(r => r.Id).Select(r => (int?)r.Id).FirstOrDefaultAsync(ct);
            if (id is null) return null;
            // The status check makes this safe when another worker picked the same row.
            var claimed = await db.Reviews.Where(r => r.Id == id && r.Status == ReviewStatus.Queued).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, ReviewStatus.Running).SetProperty(r => r.StartedAt, now)
                .SetProperty(r => r.NextAttemptAt, (DateTime?)null).SetProperty(r => r.Attempts, r => r.Attempts + 1), ct);
            if (claimed == 1) return id;
        }
    }

    private async Task RequeueInterruptedAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GanderDb>();
        await db.Reviews.Where(r => r.Status == ReviewStatus.Running).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ReviewStatus.Queued));
    }
}
