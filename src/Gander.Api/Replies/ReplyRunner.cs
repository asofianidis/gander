using System.Text.Json;
using Gander.Api.Ai;
using Gander.Api.Alerts;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Gander.Api.Reviews;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Replies;

/// <summary>Answers one comment in a thread that started with a finding.</summary>
public class ReplyRunner(
    GanderDb db, GitHubClient github, ModelChoice models, SpendBudget budget, FindingTracker tracker, CheckRuns checks, AlertSender alerts, ILogger<ReplyRunner> log)
{
    private const string Marker = "<!-- gander:reply -->";
    private const string Command = "/gander";
    private const int MaxAnswersPerThread = 10;
    private const int MaxFileChars = 60_000;

    public async Task RunAsync(ThreadReply reply, CancellationToken ct)
    {
        var (finding, review) = (reply.Finding, reply.Finding.Review);
        var repo = review.Repository;
        var root = finding.GitHubCommentId!.Value;
        var thread = (await github.ListReviewCommentsAsync(repo, review.PrNumber, ct)).Where(c => c.Id == root || c.InReplyToId == root).OrderBy(c => c.Id).ToList();
        if (thread.SingleOrDefault(c => c.Id == reply.GitHubCommentId) is not { } comment) return; // Deleted in the meantime.

        var asked = comment.Body.TrimStart().StartsWith(Command, StringComparison.OrdinalIgnoreCase);
        if (asked && comment.Body.Trim()[Command.Length..].Trim().Equals("dismiss", StringComparison.OrdinalIgnoreCase))
        {
            await SetStateAsync(FindingState.Dismissed, null);
            await ReactAsync("+1");
            return;
        }

        var people = thread.Where(c => c.Id != root && !IsOurs(c)).Select(c => c.User?.Login).Distinct().Count();
        // Two people talking to each other do not need a third voice, unless they ask for it.
        if (!asked && people > 1) return;
        if (thread.Count(IsOurs) >= MaxAnswersPerThread) return;
        if (await budget.UsedUpAsync(repo.Id, ct) is { } over) throw new UserFacingException(over);
        await ReactAsync("eyes");

        var pull = await github.GetPullAsync(repo, review.PrNumber, ct);
        var file = await github.GetFileAsync(repo, finding.Path, pull.Head.Sha, ct);
        if (file?.Length > MaxFileChars) file = null;
        var (client, provider, model) = await models.ForAsync(repo.ProviderId, repo.Model, ct);
        var conversation = thread.Where(c => c.Id != root && c.Id <= comment.Id).Select(c => (IsOurs(c) ? "You" : c.User?.Login ?? "ghost", c.Body.Replace(Marker, "").Trim()));
        AiReply answer;
        try { answer = await client.CompleteAsync(new AiRequest(model, ReplyPrompt.System, ReplyPrompt.BuildUser(finding, file, conversation), ReplyPrompt.Schema, provider.Effort), ct); }
        catch (AiException e) when (e.Billed is not null)
        {
            await CountAsync(e.Billed);
            throw;
        }
        await CountAsync(answer);

        ModelReply parsed;
        try { parsed = ReplyPrompt.Parse(answer.Text); }
        catch (JsonException e) { throw new AiException($"{model} did not answer in the expected format.", e); }

        await github.ReplyToReviewCommentAsync(repo, review.PrNumber, root, $"{ReviewComment.Clean(parsed.Reply.Trim())}\n\n{Marker}", ct);
        if (finding.State == FindingState.Open && parsed.Verdict != ReplyVerdict.Keep)
            await SetStateAsync(parsed.Verdict == ReplyVerdict.Fixed ? FindingState.Fixed : FindingState.Dismissed, parsed.Verdict == ReplyVerdict.Fixed ? pull.Head.Sha : null);

        // Counted with the review the finding came from, so the dashboard and the budget include it.
        async Task CountAsync(AiReply billed)
        {
            var (_, cost) = await models.PriceAsync(model, billed, ct);
            await db.Reviews.Where(r => r.Id == review.Id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.InputTokens, r => r.InputTokens + billed.InputTokens)
                .SetProperty(r => r.OutputTokens, r => r.OutputTokens + billed.OutputTokens)
                .SetProperty(r => r.CostUsd, r => r.CostUsd + cost), ct);
            await alerts.CheckBudgetAsync(repo, ct);
        }

        static bool IsOurs(GhPostedComment c) => c.Body.Contains(Marker);

        async Task SetStateAsync(FindingState state, string? sha)
        {
            await tracker.SetStateAsync([finding], state, sha, ct);
            await checks.RefreshAsync(review.RepositoryId, review.PrNumber, ct);
        }

        async Task ReactAsync(string reaction)
        {
            try { await github.ReactToReviewCommentAsync(repo, comment.Id, reaction, ct); }
            catch (GitHubException e) { log.LogWarning(e, "Could not react to a reply"); }
        }
    }
}
