using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Analytics;

/// <summary>Reads thumbs up and down from review comments. GitHub sends no webhook for reactions.</summary>
public class FeedbackSync(IServiceScopeFactory scopes, ILogger<FeedbackSync> log) : BackgroundService
{
    private static readonly TimeSpan Window = TimeSpan.FromDays(14);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { await SyncAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception e) { log.LogError(e, "Feedback sync failed"); }
        }
    }

    public async Task SyncAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GanderDb>();
        var github = scope.ServiceProvider.GetRequiredService<GitHubClient>();

        var since = DateTime.UtcNow - Window;
        var findings = await db.Findings.Include(f => f.Review.Repository.Installation)
            .Where(f => f.GitHubCommentId != null && f.Review.QueuedAt >= since
                        && f.Review.Repository.Installation != null && !f.Review.Repository.Installation.Suspended)
            .ToListAsync(ct);

        foreach (var pull in findings.GroupBy(f => (f.Review.Repository, f.Review.PrNumber)))
        {
            try
            {
                var comments = (await github.ListReviewCommentsAsync(pull.Key.Repository, pull.Key.PrNumber, ct)).ToDictionary(c => c.Id);
                foreach (var finding in pull)
                {
                    if (comments.GetValueOrDefault(finding.GitHubCommentId!.Value)?.Reactions is { } reactions)
                        (finding.ThumbsUp, finding.ThumbsDown) = (reactions.PlusOne, reactions.MinusOne);
                }
                await db.SaveChangesAsync(ct);
            }
            catch (Exception e) when (e is GitHubException or HttpRequestException or UserFacingException)
            {
                log.LogWarning(e, "Could not read feedback for {Repository}#{Number}", pull.Key.Repository.FullName, pull.Key.PrNumber);
            }
        }
    }
}
