using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Replies;

public class ReplySignal : ReviewSignal;

/// <summary>Answers replies one at a time. Like reviews, they wait in the database, so they survive restarts.</summary>
public class ReplyWorker(IServiceScopeFactory scopes, ReplySignal signal, IConfiguration config, ILogger<ReplyWorker> log) : BackgroundService
{
    private const int MaxAttempts = 3;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await RunNextAsync(ct)) await signal.WaitAsync(TimeSpan.FromMinutes(1), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception e)
            {
                log.LogError(e, "Reply worker error");
                await Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None);
            }
        }
    }

    private async Task<bool> RunNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GanderDb>();
        var reply = await db.ThreadReplies.Include(r => r.Finding.Review.Repository.Installation).Where(r => !r.Done).OrderBy(r => r.Id).FirstOrDefaultAsync(ct);
        if (reply is null) return false;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await scope.ServiceProvider.GetRequiredService<ReplyRunner>().RunAsync(reply, ct);
                break;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "Reply {ReplyId}: attempt {Attempt} failed", reply.Id, attempt);
                if (attempt < MaxAttempts && e is (AiException { Transient: true } or GitHubException { Transient: true } or HttpRequestException or OperationCanceledException))
                {
                    await Task.Delay(TimeSpan.FromSeconds(config.GetValue("RetryDelaySeconds", 60) * attempt / 2.0), ct);
                    continue;
                }
                reply.Error = e is AiException or GitHubException or UserFacingException ? e.Message : "Something went wrong inside Gander. The server log has the details.";
                await ApologizeAsync(scope.ServiceProvider.GetRequiredService<GitHubClient>(), reply, ct);
                break;
            }
        }
        reply.Done = true;
        await db.SaveChangesAsync(CancellationToken.None);
        return true;
    }

    /// <summary>Whoever asked should not have to wait for an answer that will not come. Admins can read the reason in the app.</summary>
    private async Task ApologizeAsync(GitHubClient github, ThreadReply reply, CancellationToken ct)
    {
        try { await github.ReactToReviewCommentAsync(reply.Finding.Review.Repository, reply.GitHubCommentId, "confused", ct); }
        catch (Exception e) when (e is GitHubException or HttpRequestException or UserFacingException or OperationCanceledException) { log.LogWarning(e, "Could not react to a reply"); }
    }
}
