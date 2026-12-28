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

    private const string Help =
        """
        **What you can ask Gander here**

        - `/gander review` reviews this pull request now
        - `/gander pause` stops reviews of new commits on this pull request
        - `/gander resume` starts them again, and reviews what was missed
        - `/gander help` shows this list

        Reply to a finding to ask about it or disagree, or reply `/gander dismiss` to dismiss it.
        """;

    public static void MapGitHubWebhook(this IEndpointRouteBuilder app)
    {
        app.MapPost(GitHubEndpoints.WebhookPath, async (HttpRequest request, GanderDb db, SecretProtector secrets,
            GitHubConnection connection, ReviewQueue queue, GitHubClient github, ReplySignal replies, CheckRuns checks, PullTracker pulls, ILogger<GitHubClient> log) =>
        {
            var apps = await db.GitHubApps.AsNoTracking().Where(a => a.EncryptedWebhookSecret != null).ToListAsync();
            if (apps.Count == 0) return Results.NotFound();

            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer);
            var body = buffer.ToArray();
            // All apps share this address. GitHub says which one is calling, but only the signature proves it.
            var claimed = request.Headers["X-GitHub-Hook-Installation-Target-ID"].ToString();
            var sender = apps.OrderByDescending(a => a.AppId.ToString() == claimed)
                .FirstOrDefault(a => IsSignedBy(a));
            if (sender is null) return Results.Unauthorized();

            bool IsSignedBy(GitHubApp candidate)
            {
                try { return IsSignatureValid(body, secrets.Unprotect(candidate.EncryptedWebhookSecret!), request.Headers["X-Hub-Signature-256"]); }
                catch (CryptographicException e)
                {
                    // Must not keep the other apps from being heard.
                    log.LogWarning(e, "The webhook secret of the GitHub App {App} cannot be read", candidate.Name);
                    return false;
                }
            }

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
                    if (await FindRepositoryAsync(db, sender, payload) is { } repo)
                    {
                        if (payload.Action == "reopened") await pulls.UpdateAsync(repo, payload.PullRequest, CancellationToken.None);
                        await queue.EnqueueAutomaticAsync(repo, payload.PullRequest, CancellationToken.None);
                    }
                    break;

                case "pull_request" when payload is { Action: "closed", PullRequest: { } closed }:
                    if (await FindRepositoryAsync(db, sender, payload) is { } closedIn) await pulls.UpdateAsync(closedIn, closed, CancellationToken.None);
                    break;

                // Somebody with write access pressed "Re-run" on GitHub.
                case "check_run" or "check_suite" when payload.Action == "rerequested" && (payload.CheckRun ?? payload.CheckSuite) is { } check:
                    if (await FindRepositoryAsync(db, sender, payload) is { Enabled: true } checkedRepo && await FindPullAsync(db, checkedRepo, check) is { } number)
                    {
                        var pull = await github.GetPullAsync(checkedRepo, number, CancellationToken.None);
                        if (pull.State == "open") await queue.EnqueueRequestedAsync(checkedRepo, pull, ReviewTrigger.Command, false, null, payload.Sender?.Login, CancellationToken.None);
                    }
                    break;

                case "merge_group" when payload is { Action: "checks_requested", MergeGroup: { } group }:
                    if (await FindRepositoryAsync(db, sender, payload) is { Enabled: true } queued) await checks.PassQueueAsync(queued, group.HeadSha, CancellationToken.None);
                    break;

                case "issue_comment" when payload is { Action: "created", Comment: { } comment, Issue: { PullRequest: not null } issue }
                                          && comment.User?.Type != "Bot" && ParseCommand(comment.Body) is { } command
                                          && ReviewQueue.IsCollaborator(comment.AuthorAssociation):
                    if (await FindRepositoryAsync(db, sender, payload) is { Enabled: true } target)
                    {
                        var who = comment.User?.Login;
                        switch (command)
                        {
                            case "review":
                                var pull = await github.GetPullAsync(target, issue.Number, CancellationToken.None);
                                await queue.EnqueueRequestedAsync(target, pull, ReviewTrigger.Command, false, null, who, CancellationToken.None);
                                break;
                            case "pause":
                                await queue.SetPausedAsync(target, issue.Number, true, null, who, CancellationToken.None);
                                break;
                            case "resume":
                                await queue.SetPausedAsync(target, issue.Number, false, await github.GetPullAsync(target, issue.Number, CancellationToken.None), who, CancellationToken.None);
                                break;
                            default:
                                await github.CommentAsync(target, issue.Number, command is "help" or "" ? Help : $"Gander does not know that command.\n\n{Help}", CancellationToken.None);
                                break;
                        }
                        try { await github.ReactToCommentAsync(target, comment.Id, command is "review" or "resume" ? "eyes" : "+1", CancellationToken.None); }
                        catch (GitHubException e) { log.LogWarning(e, "Could not react to a command"); }
                    }
                    break;
            }

            if (request.Headers["X-GitHub-Event"] == "pull_request_review_comment" && payload is { Action: "created", Comment: { InReplyToId: { } root } answer }
                && answer.User?.Type != "Bot" && ReviewQueue.IsCollaborator(answer.AuthorAssociation)
                && await FindRepositoryAsync(db, sender, payload) is { Enabled: true, ReplyToComments: true } discussed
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

    /// <returns>The word after "/gander", which may be empty, or null when the comment is not a command.</returns>
    private static string? ParseCommand(string body)
    {
        var words = body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && words[0].Equals("/gander", StringComparison.OrdinalIgnoreCase) ? words.ElementAtOrDefault(1)?.ToLowerInvariant() ?? "" : null;
    }

    private static async Task<int?> FindPullAsync(GanderDb db, Repository repo, GhCheckEvent check) =>
        int.TryParse(check.ExternalId, out var number) ? number
        : check.PullRequests?.FirstOrDefault()?.Number
            ?? await db.Reviews.Where(r => r.RepositoryId == repo.Id && r.HeadSha == check.HeadSha && !r.DryRun).Select(r => (int?)r.PrNumber).FirstOrDefaultAsync();

    /// <summary>Finds the repository only if the app that sent the webhook is the one that reviews it, so no app can act on another's.</summary>
    private static Task<Repository?> FindRepositoryAsync(GanderDb db, GitHubApp sender, GhWebhookPayload payload)
    {
        var id = payload.Repository?.Id;
        return db.Repositories.Include(r => r.Installation).SingleOrDefaultAsync(r => r.GitHubId == id && r.Installation!.GitHubAppId == sender.Id);
    }

    public static bool IsSignatureValid(byte[] body, string secret, string? header)
    {
        const string prefix = "sha256=";
        if (header is null || !header.StartsWith(prefix)) return false;
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(header[prefix.Length..]));
    }
}
