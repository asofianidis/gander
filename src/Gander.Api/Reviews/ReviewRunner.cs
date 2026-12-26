using System.Net;
using System.Text.Json;
using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>Runs one review from start to finish.</summary>
public class ReviewRunner(GanderDb db, GitHubClient github, IAiClientFactory ai, SecretProtector secrets, ILogger<ReviewRunner> log)
{
    // Roughly 60-80K tokens. Models find more in a few focused passes than in one enormous one.
    private const int MaxCharsPerCall = 240_000;
    private const int MaxCalls = 8;
    private const int MaxContextChars = 60_000;

    public async Task RunAsync(int reviewId, CancellationToken ct)
    {
        var review = await db.Reviews.Include(r => r.Repository.Installation).SingleAsync(r => r.Id == reviewId, ct);
        try
        {
            await ReviewAsync(review, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // Shutting down. The worker puts it back in the queue.
        }
        catch (Exception e)
        {
            log.LogError(e, "Review {ReviewId} failed", reviewId);
            review.Status = ReviewStatus.Failed;
            review.Error = e is AiException or GitHubException or UserFacingException
                ? e.Message
                : "Something went wrong inside Gander. The server log has the details.";
        }

        review.CompletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private async Task ReviewAsync(Review review, CancellationToken ct)
    {
        var repo = review.Repository;
        var pull = await github.GetPullAsync(repo, review.PrNumber, ct);
        // The branch may have moved while this waited. Review what is there now.
        (review.HeadSha, review.PrTitle, review.Additions, review.Deletions) = (pull.Head.Sha, pull.Title, pull.Additions, pull.Deletions);
        if (pull.State != "open" && review.Trigger is (ReviewTrigger.Opened or ReviewTrigger.Push))
        {
            review.Status = ReviewStatus.Superseded;
            return;
        }

        var prompt = await PromptAsync(review, ct);
        var (client, model, effort) = await ModelAsync(review, ct);
        await db.SaveChangesAsync(ct);

        var (batches, skipped) = await CollectAsync(repo, pull, ct);
        review.FilesSkipped = skipped;
        review.FilesReviewed = batches.Sum(b => b.Count);

        var previous = review.DryRun ? [] : await db.Findings.AsNoTracking()
            .Where(f => f.Review.RepositoryId == repo.Id && f.Review.PrNumber == review.PrNumber && !f.Review.DryRun
                        && f.ReviewId != review.Id && f.Review.Status == ReviewStatus.Completed)
            .OrderByDescending(f => f.Id).Take(100).ToListAsync(ct);

        var results = new List<ModelReview>();
        double? cost = 0;
        for (var i = 0; i < batches.Count; i++)
        {
            var request = new AiRequest(model, ReviewPrompt.BuildSystem(prompt),
                ReviewPrompt.BuildUser(pull, repo.FullName, batches[i], previous, i + 1, batches.Count), ReviewPrompt.Schema, effort);
            results.Add(await AskAsync(request));
        }

        review.Risk = results.Count == 0 ? RiskLevel.Low : results.Max(r => r.Risk);
        review.Summary = results.Count == 0 ? "There were no reviewable files in this pull request." : string.Join("\n\n", results.Select(r => r.Summary.Trim()));

        var files = batches.SelectMany(b => b).ToDictionary(f => f.Diff.Path, f => f.Diff);
        var eligible = results.SelectMany(r => r.Findings)
            .Where(f => files.ContainsKey(f.Path) && f.Severity >= repo.MinSeverity)
            .OrderByDescending(f => f.Severity).ToList();
        foreach (var f in eligible.Take(repo.MaxComments))
        {
            var start = f.StartLine == f.Line ? null : f.StartLine;
            var inline = files[f.Path].CanComment(start, f.Line);
            review.Findings.Add(new Finding
            {
                Path = f.Path, StartLine = start, Line = f.Line, Severity = f.Severity, Category = f.Category,
                Title = f.Title.Trim(), Body = f.Body.Trim(),
                // A suggestion replaces the commented lines, so it means nothing anywhere else.
                Suggestion = inline ? f.Suggestion : null,
            });
        }
        await db.SaveChangesAsync(ct);

        if (!review.DryRun)
        {
            var replaced = await db.Reviews.AnyAsync(r => r.RepositoryId == repo.Id && r.PrNumber == review.PrNumber && !r.DryRun
                && r.Id > review.Id && r.Status != ReviewStatus.Failed, ct);
            if (replaced)
            {
                review.Status = ReviewStatus.Superseded;
                return;
            }

            // Staying quiet when a push adds nothing new keeps busy pull requests readable.
            var quiet = review.Findings.Count == 0 && review.Trigger == ReviewTrigger.Push
                && await db.Reviews.AnyAsync(r => r.RepositoryId == repo.Id && r.PrNumber == review.PrNumber && r.GitHubReviewId != null, ct);
            if (!quiet)
                await PostAsync(review, repo, files, eligible.Count - review.Findings.Count, ct);
        }
        review.Status = ReviewStatus.Completed;

        async Task<ModelReview> AskAsync(AiRequest request)
        {
            for (var attempt = 1; ; attempt++)
            {
                var reply = await client.CompleteAsync(request, ct);
                review.InputTokens += reply.InputTokens;
                review.OutputTokens += reply.OutputTokens;
                // Providers often append a snapshot date. Anything else means another model answered.
                var answeredBy = reply.Model.StartsWith(model) ? model : reply.Model;
                review.Model = answeredBy;
                var price = await db.ModelPrices.AsNoTracking().SingleOrDefaultAsync(p => p.Model == answeredBy, ct);
                cost = price is null ? null : cost + (reply.InputTokens * price.InputPerMillion + reply.OutputTokens * price.OutputPerMillion) / 1e6;
                review.CostUsd = cost;

                try { return ReviewPrompt.Parse(reply.Text); }
                catch (JsonException e) when (attempt == 1)
                {
                    log.LogWarning("Review {ReviewId}: {Model} sent an unreadable reply, asking again. {Error}", review.Id, model, e.Message);
                    request = request with { User = $"{request.User}\n\nAn earlier attempt could not be read: {e.Message} Reply with only the JSON object described in your instructions." };
                }
                catch (JsonException e)
                {
                    throw new AiException($"{model} did not return a review in the expected format. Try a different model.", e);
                }
            }
        }
    }

    private async Task<string> PromptAsync(Review review, CancellationToken ct)
    {
        var id = review.PromptId ?? review.Repository.PromptId;
        var prompt = await db.Prompts.SingleOrDefaultAsync(p => id == null ? p.IsDefault : p.Id == id, ct)
            ?? throw new UserFacingException("No default prompt is set.");
        review.Prompt = prompt;
        review.PromptVersion = prompt.CurrentVersion;
        return (await db.PromptVersions.AsNoTracking().SingleAsync(v => v.PromptId == prompt.Id && v.Version == prompt.CurrentVersion, ct)).Content;
    }

    private async Task<(IAiClient Client, string Model, string? Effort)> ModelAsync(Review review, CancellationToken ct)
    {
        var id = review.Repository.ProviderId;
        var provider = await db.Providers.SingleOrDefaultAsync(p => id == null ? p.IsDefault : p.Id == id, ct)
            ?? throw new UserFacingException("Add an AI provider before running reviews.");
        var model = (id is null ? null : review.Repository.Model) ?? provider.DefaultModel;
        (review.Provider, review.ProviderKind, review.Model) = (provider, provider.Kind, model);
        return (ai.Create(ProviderEndpoints.Credentials(provider, secrets)), model, provider.Effort);
    }

    /// <summary>Gathers the files to review and packs them into as few model calls as fit.</summary>
    private async Task<(List<List<ReviewFile>> Batches, int Skipped)> CollectAsync(Repository repo, GhPull pull, CancellationToken ct)
    {
        var ignore = new IgnoreFilter(repo.IgnorePaths);
        var batches = new List<List<ReviewFile>>();
        int skipped = 0, room = 0;

        foreach (var file in await github.ListFilesAsync(repo, pull.Number, ct))
        {
            // GitHub leaves out the patch for binary files and very large diffs.
            if (file.Patch is null || ignore.IsIgnored(file.Filename)) { skipped++; continue; }

            var diff = new DiffFile(file.Filename, file.Patch);
            string? content = null;
            // An added file is already complete in its diff.
            if (repo.IncludeFileContext && file.Status is ("modified" or "renamed" or "changed"))
            {
                content = await github.GetFileAsync(repo, file.Filename, pull.Head.Sha, ct);
                if (content?.Length > MaxContextChars) content = null;
            }

            var item = new ReviewFile(diff, file.Status, content);
            if (item.Size > MaxCharsPerCall) item = item with { Content = null };
            if (item.Size > MaxCharsPerCall) { skipped++; continue; }

            if (item.Size > room)
            {
                if (batches.Count == MaxCalls) { skipped++; continue; }
                batches.Add([]);
                room = MaxCharsPerCall;
            }
            batches[^1].Add(item);
            room -= item.Size;
        }
        return (batches, skipped);
    }

    private async Task PostAsync(Review review, Repository repo, Dictionary<string, DiffFile> files, int omitted, CancellationToken ct)
    {
        var inline = review.Findings.Where(f => files[f.Path].CanComment(f.StartLine, f.Line)).ToList();
        var request = new GhCreateReview(review.HeadSha, ReviewComment.Summary(review, review.Findings, review.Findings.Except(inline).ToList(), omitted),
            "COMMENT",
            inline.Select(f => new GhReviewComment(f.Path, f.Line!.Value, "RIGHT", ReviewComment.Inline(f),
                f.StartLine, f.StartLine is null ? null : "RIGHT")).ToList());
        try
        {
            review.GitHubReviewId = (await github.CreateReviewAsync(repo, review.PrNumber, request, ct)).Id;
        }
        catch (GitHubException e) when (e.Status == HttpStatusCode.UnprocessableEntity && inline.Count > 0)
        {
            // One comment GitHub cannot place rejects the whole review. Losing the placement beats losing the review.
            log.LogWarning(e, "Review {ReviewId}: posting inline comments failed, posting one comment instead", review.Id);
            foreach (var f in inline) f.Suggestion = null;
            request = request with { Body = ReviewComment.Summary(review, review.Findings, review.Findings, omitted), Comments = [] };
            review.GitHubReviewId = (await github.CreateReviewAsync(repo, review.PrNumber, request, ct)).Id;
            return;
        }

        if (inline.Count == 0) return;
        try
        {
            // GitHub does not return comment ids when creating a review, so find ours by their markers.
            var posted = await github.ListReviewCommentsAsync(repo, review.PrNumber, ct);
            foreach (var f in inline) f.GitHubCommentId = posted.FirstOrDefault(c => c.Body.Contains(ReviewComment.Marker(f)))?.Id;
        }
        catch (Exception e) when (e is GitHubException or HttpRequestException)
        {
            // The review is already up. Only feedback tracking is lost.
            log.LogWarning(e, "Review {ReviewId}: could not read back comment ids", review.Id);
        }
    }
}
