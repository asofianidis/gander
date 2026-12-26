using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>Runs one review from start to finish.</summary>
public class ReviewRunner(
    GanderDb db, GitHubClient github, IAiClientFactory ai, SecretProtector secrets, ReviewSignal signal, IConfiguration config, ILogger<ReviewRunner> log)
{
    // Roughly 60-80K tokens. Models find more in a few focused passes than in one enormous one.
    private const int MaxCharsPerCall = 240_000;
    private const int MaxCalls = 8;
    private const int MaxContextChars = 60_000;
    private const int MaxAttempts = 4;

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
            review.Error = e switch
            {
                AiException or GitHubException or UserFacingException => e.Message,
                HttpRequestException => "Could not reach GitHub.",
                OperationCanceledException => "The request timed out.",
                _ => "Something went wrong inside Gander. The server log has the details.",
            };
            if (IsTransient(e) && review.Attempts < MaxAttempts)
            {
                // By default after 1, 4 and 16 minutes.
                var delay = TimeSpan.FromSeconds(config.GetValue("RetryDelaySeconds", 60) * Math.Pow(4, review.Attempts - 1));
                log.LogWarning(e, "Review {ReviewId} failed on attempt {Attempt}, trying again in {Delay}", reviewId, review.Attempts, delay);
                (review.Status, review.NextAttemptAt) = (ReviewStatus.Queued, DateTime.UtcNow + delay);
                await db.SaveChangesAsync(CancellationToken.None);
                signal.Set();
                return;
            }
            log.LogError(e, "Review {ReviewId} failed", reviewId);
            review.Status = ReviewStatus.Failed;
        }

        if (review.Status != ReviewStatus.Failed) review.Error = null;
        review.Checkpoint = null;
        review.CompletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(CancellationToken.None);
        if (review.Status == ReviewStatus.Failed) await ReportFailureAsync(review, ct);
    }

    private static bool IsTransient(Exception e) =>
        e is AiException { Transient: true } or GitHubException { Transient: true } or HttpRequestException or OperationCanceledException;

    /// <summary>Says on the pull request that the review failed, so silence is not mistaken for approval.</summary>
    private async Task ReportFailureAsync(Review review, CancellationToken ct)
    {
        // Whoever starts a review in the app sees the result there.
        if (review.DryRun || review.Trigger == ReviewTrigger.Manual) return;
        try
        {
            var previous = await db.Reviews.Where(r => r.RepositoryId == review.RepositoryId && r.PrNumber == review.PrNumber && !r.DryRun && r.Id < review.Id)
                .OrderByDescending(r => r.Id).Select(r => (ReviewStatus?)r.Status).FirstOrDefaultAsync(ct);
            if (previous == ReviewStatus.Failed) return; // Once is enough while the cause is the same.

            // The reason can name accounts or servers, so it stays in the app.
            var commands = await db.GitHubApps.AnyAsync(a => a.WebhookActive, ct);
            await github.CommentAsync(review.Repository, review.PrNumber,
                $"Gander could not review {ReviewComment.ShortSha(review)}, so **nothing here has been checked**. An admin can see the reason in Gander."
                + (commands ? " Comment `/gander review` to try again." : ""), ct);
        }
        catch (Exception e) when (e is GitHubException or HttpRequestException or UserFacingException or OperationCanceledException)
        {
            log.LogWarning(e, "Review {ReviewId}: could not report the failure on the pull request", review.Id);
        }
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

        if (review.Attempts > 1)
        {
            // An earlier attempt may have posted its review and then been cut off before recording that.
            if (!review.DryRun && await FindPostedAsync(review, ct) is { } posted)
            {
                review.GitHubReviewId = posted.Id;
                review.Findings = await db.Findings.Where(f => f.ReviewId == review.Id).ToListAsync(ct);
                await LinkCommentsAsync(review, ct);
                review.Status = ReviewStatus.Completed;
                return;
            }
            await db.Findings.Where(f => f.ReviewId == review.Id).ExecuteDeleteAsync(ct);
        }

        var prompt = await PromptAsync(review, ct);
        var (client, model, effort) = await ModelAsync(review, ct);
        await db.SaveChangesAsync(ct);

        var (batches, skipped) = await CollectAsync(repo, pull, ct);

        var previous = review.DryRun ? [] : await db.Findings.AsNoTracking()
            .Where(f => f.Review.RepositoryId == repo.Id && f.Review.PrNumber == review.PrNumber && !f.Review.DryRun
                        && f.ReviewId != review.Id && f.Review.Status == ReviewStatus.Completed)
            .OrderByDescending(f => f.Id).Take(100).ToListAsync(ct);

        var results = new List<ModelReview>();
        review.FilesReviewed = 0;
        var checkpoint = review.Checkpoint is null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(review.Checkpoint)!;
        double? cost = review.InputTokens > 0 ? review.CostUsd : 0;
        AiException? failure = null;
        for (var i = 0; i < batches.Count; i++)
        {
            var request = new AiRequest(model, ReviewPrompt.BuildSystem(prompt),
                ReviewPrompt.BuildUser(pull, repo.FullName, batches[i], previous, i + 1, batches.Count), ReviewPrompt.Schema, effort);
            try
            {
                if (failure is { Transient: true }) throw failure; // The provider is down, so the rest would fail too.
                results.Add(await AskAsync(request));
                review.FilesReviewed += batches[i].Count;
            }
            catch (AiException e) when (!e.Transient || review.Attempts >= MaxAttempts)
            {
                failure ??= e;
                log.LogWarning(e, "Review {ReviewId}: part {Part} of {Parts} failed", review.Id, i + 1, batches.Count);
                skipped.AddRange(batches[i].Select(f => new SkippedFile(SkipReason.Failed, f.Diff.Path)));
            }
        }
        review.FilesSkipped = skipped.Count;
        review.SkippedFiles = SkippedFile.Serialize(skipped);
        // Part of a review is worth posting, as long as it says what is missing.
        if (results.Count == 0 && failure is not null) throw failure;

        // Without a reply there is nothing to base a risk on, and "low" would read as an approval.
        review.Risk = results.Count == 0 ? null : results.Max(r => r.Risk);
        review.Summary = results.Count == 0
            ? skipped.Any(f => f.Missed) ? "None of the changed files could be reviewed." : "There is nothing to review here. Every changed file is ignored or binary."
            : string.Join("\n\n", results.Select(r => r.Summary.Trim()));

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
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{request.Model}\0{request.Effort}\0{request.System}\0{request.User}")));
            if (checkpoint.TryGetValue(key, out var saved)) return ReviewPrompt.Parse(saved);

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

                try
                {
                    var parsed = ReviewPrompt.Parse(reply.Text);
                    checkpoint[key] = reply.Text;
                    review.Checkpoint = JsonSerializer.Serialize(checkpoint);
                    await db.SaveChangesAsync(ct);
                    return parsed;
                }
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
    private async Task<(List<List<ReviewFile>> Batches, List<SkippedFile> Skipped)> CollectAsync(Repository repo, GhPull pull, CancellationToken ct)
    {
        var ignore = new IgnoreFilter(repo.IgnorePaths);
        var batches = new List<List<ReviewFile>>();
        var skipped = new List<SkippedFile>();
        var room = 0;

        foreach (var file in await github.ListFilesAsync(repo, pull.Number, ct))
        {
            if (ignore.IsIgnored(file.Filename)) { Skip(SkipReason.Ignored); continue; }
            // GitHub leaves out the patch for binary files and very large diffs. Only the second kind counts lines.
            if (file.Patch is null) { Skip(file.Additions + file.Deletions > 0 ? SkipReason.TooLarge : SkipReason.NoText); continue; }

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
            if (item.Size > MaxCharsPerCall) { Skip(SkipReason.TooLarge); continue; }

            if (item.Size > room)
            {
                if (batches.Count == MaxCalls) { Skip(SkipReason.OverLimit); continue; }
                batches.Add([]);
                room = MaxCharsPerCall;
            }
            batches[^1].Add(item);
            room -= item.Size;

            void Skip(SkipReason reason) => skipped.Add(new SkippedFile(reason, file.Filename));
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

        if (inline.Count > 0) await LinkCommentsAsync(review, ct);
    }

    private async Task<GhPostedReview?> FindPostedAsync(Review review, CancellationToken ct) =>
        (await github.ListReviewsAsync(review.Repository, review.PrNumber, ct)).FirstOrDefault(r => r.Body?.Contains(ReviewComment.Marker(review)) == true);

    private async Task LinkCommentsAsync(Review review, CancellationToken ct)
    {
        try
        {
            // GitHub does not return comment ids when creating a review, so find ours by their markers.
            var posted = await github.ListReviewCommentsAsync(review.Repository, review.PrNumber, ct);
            foreach (var f in review.Findings) f.GitHubCommentId = posted.FirstOrDefault(c => c.Body.Contains(ReviewComment.Marker(f)))?.Id;
        }
        catch (Exception e) when (e is GitHubException or HttpRequestException)
        {
            // The review is already up. Only feedback tracking is lost.
            log.LogWarning(e, "Review {ReviewId}: could not read back comment ids", review.Id);
        }
    }
}
