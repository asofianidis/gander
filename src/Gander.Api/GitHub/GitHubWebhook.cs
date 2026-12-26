using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Gander.Api.Replies;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.GitHub;

public static class GitHubWebhook
{
    // GitHub caps payloads at 25 MB.
    private const int MaxBody = 25 * 1024 * 1024;

    public static void MapGitHubWebhook(this IEndpointRouteBuilder app)
    {
        app.MapPost(GitHubEndpoints.WebhookPath, async (HttpRequest request, GanderDb db, SecretProtector secrets,
            GitHubConnection connection, ReviewQueue queue, GitHubClient github, ReplySignal replies, CheckRuns checks, ILogger<GitHubClient> log) =>
        {
            var gitHubApp = await db.GitHubApps.AsNoTracking().SingleOrDefaultAsync();
            if (gitHubApp?.EncryptedWebhookSecret is null) return Results.NotFound();

            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer);
            var body = buffer.ToArray();
            if (!IsSignatureValid(body, secrets.Unprotect(gitHubApp.EncryptedWebhookSecret), request.Headers["X-Hub-Signature-256"]))
                return Results.Unauthorized();

            var payload = JsonSerializer.Deserialize<GhWebhookPayload>(body, GitHubClient.Json)!;
            switch (request.Headers["X-GitHub-Event"].ToString())
            {
                // Renames and default branch changes arrive as repository events.
                case "installation" or "installation_repositories" or "repository":
                    // Not tied to the request: GitHub hangs up after 10 seconds and a large sync can take longer.
                    await connection.SyncAsync(CancellationToken.None);
                    break;

                case "pull_request" when payload.Action is ("opened" or "reopened" or "synchronize" or "ready_for_review")
                                         && payload.PullRequest is not null:
                    if (await FindRepositoryAsync(db, payload) is { } repo)
                        await queue.EnqueueAutomaticAsync(repo, payload.PullRequest, CancellationToken.None);
                    break;

                // Somebody with write access pressed "Re-run" on GitHub.
                case "check_run" or "check_suite" when payload.Action == "rerequested" && (payload.CheckRun ?? payload.CheckSuite) is { } check:
                    if (await FindRepositoryAsync(db, payload) is { Enabled: true } checkedRepo && await FindPullAsync(db, checkedRepo, check) is { } number)
                    {
                        var pull = await github.GetPullAsync(checkedRepo, number, CancellationToken.None);
                        if (pull.State == "open") await queue.EnqueueRequestedAsync(checkedRepo, pull, ReviewTrigger.Command, false, null, payload.Sender?.Login, CancellationToken.None);
                    }
                    break;

                case "merge_group" when payload is { Action: "checks_requested", MergeGroup: { } group }:
                    if (await FindRepositoryAsync(db, payload) is { Enabled: true } queued) await checks.PassQueueAsync(queued, group.HeadSha, CancellationToken.None);
                    break;

                case "issue_comment" when payload is { Action: "created", Comment: { } comment, Issue: { PullRequest: not null } issue }
                                          && comment.Body.Trim().StartsWith("/gander review", StringComparison.OrdinalIgnoreCase)
                                          && ReviewQueue.IsCollaborator(comment.AuthorAssociation):
                    if (await FindRepositoryAsync(db, payload) is { Enabled: true } target)
                    {
                        var pull = await github.GetPullAsync(target, issue.Number, CancellationToken.None);
                        await queue.EnqueueRequestedAsync(target, pull, ReviewTrigger.Command, false, null, comment.User?.Login, CancellationToken.None);
                        try { await github.ReactToCommentAsync(target, comment.Id, "eyes", CancellationToken.None); }
                        catch (GitHubException e) { log.LogWarning(e, "Could not react to the review command"); }
                    }
                    break;
            }

            if (request.Headers["X-GitHub-Event"] == "pull_request_review_comment" && payload is { Action: "created", Comment: { InReplyToId: { } root } answer }
                && answer.User?.Type != "Bot" && ReviewQueue.IsCollaborator(answer.AuthorAssociation)
                && await FindRepositoryAsync(db, payload) is { Enabled: true, ReplyToComments: true } discussed
                && await db.Findings.Where(f => f.GitHubCommentId == root && f.Review.RepositoryId == discussed.Id && f.Review.TextRemovedAt == null).Select(f => (int?)f.Id).FirstOrDefaultAsync() is { } findingId
                && !await db.ThreadReplies.AnyAsync(r => r.GitHubCommentId == answer.Id))
            {
                db.ThreadReplies.Add(new ThreadReply { FindingId = findingId, GitHubCommentId = answer.Id });
                await db.SaveChangesAsync();
                replies.Set();
            }

            return Results.Accepted();
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBody));
    }

    private static async Task<int?> FindPullAsync(GanderDb db, Repository repo, GhCheckEvent check) =>
        int.TryParse(check.ExternalId, out var number) ? number
        : check.PullRequests?.FirstOrDefault()?.Number
            ?? await db.Reviews.Where(r => r.RepositoryId == repo.Id && r.HeadSha == check.HeadSha && !r.DryRun).Select(r => (int?)r.PrNumber).FirstOrDefaultAsync();

    private static Task<Repository?> FindRepositoryAsync(GanderDb db, GhWebhookPayload payload)
    {
        var id = payload.Repository?.Id;
        return db.Repositories.Include(r => r.Installation).SingleOrDefaultAsync(r => r.GitHubId == id);
    }

    public static bool IsSignatureValid(byte[] body, string secret, string? header)
    {
        const string prefix = "sha256=";
        if (header is null || !header.StartsWith(prefix)) return false;
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(header[prefix.Length..]));
    }
}
