using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gander.Api.Ai;
using Gander.Api.Alerts;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>Runs one review from start to finish.</summary>
public class ReviewRunner(
    GanderDb db, GitHubClient github, ModelChoice models, ReviewSignal signal, SpendBudget budget, FindingTracker tracker, CheckRuns checks,
    AlertSender alerts, RunningReviews running, IConfiguration config, ILogger<ReviewRunner> log)
{
    // Roughly 60-80K tokens. Models find more in a few focused passes than in one enormous one.
    private const int MaxCharsPerCall = 240_000;
    private const int MaxCalls = 8;
    private const int MaxContextChars = 60_000;
    private const int MaxRelatedChars = 30_000;
    private const int MaxGuidelineChars = 20_000;
    private const int MaxAttempts = 4;
    // Each file is a request, and GitHub allows an installation about 5,000 an hour.
    private const int MaxFullFiles = 300;

    /// <param name="stopping">Cancelled when the app shuts down, unlike when somebody cancels just this review.</param>
    public async Task RunAsync(int reviewId, CancellationToken stopping)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        running.Add(reviewId, source);
        try { await RunAsync(reviewId, source.Token, stopping); }
        finally { running.Commit(reviewId); }
    }

    private async Task RunAsync(int reviewId, CancellationToken ct, CancellationToken stopping)
    {
        var review = await db.Reviews.Include(r => r.Repository.Installation).SingleAsync(r => r.Id == reviewId, ct);
        try
        {
            await ReviewAsync(review, ct);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            throw; // Shutting down. The worker puts it back in the queue.
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A push stops the review of the commit before it.
            review.Status = await IsReplacedAsync(review, stopping) ? ReviewStatus.Superseded : ReviewStatus.Cancelled;
        }
        catch (BudgetUsedUpException e)
        {
            (review.Status, review.Error) = (ReviewStatus.Skipped, e.Message);
        }
        // A comparison is about the model it was given, so another one is no use there.
        catch (AiException e) when (review is { FallbackReason: null, ComparisonId: null, Provider.FallbackProviderId: not null })
        {
            log.LogWarning(e, "Review {ReviewId}: {Provider} failed, going on with its backup", reviewId, review.Provider.Name);
            (review.Status, review.FallbackReason) = (ReviewStatus.Queued, $"{review.Provider.Name} failed. {e.Message}");
            await db.SaveChangesAsync(CancellationToken.None);
            signal.Set();
            return;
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

        if (review.Status is not (ReviewStatus.Failed or ReviewStatus.Skipped)) review.Error = null;
        review.Checkpoint = null;
        review.CompletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(CancellationToken.None);
        // Not the review's own token, which a cancelled review has already used up.
        await checks.FinishAsync(review, stopping);
        if (review.Status == ReviewStatus.Failed) await ReportFailureAsync(review, ct);
        await alerts.ReviewFinishedAsync(review, stopping);
    }

    private class BudgetUsedUpException(string message) : Exception(message);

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
            var commands = await db.Repositories.AnyAsync(r => r.Id == review.RepositoryId && r.Installation!.GitHubApp.WebhookActive, ct);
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
        if (review.HeadSha != pull.Head.Sha) review.CheckRunId = null;
        (review.HeadSha, review.PrTitle, review.Additions, review.Deletions) = (pull.Head.Sha, pull.Title, pull.Additions, pull.Deletions);
        if (pull.State != "open" && review.Trigger is (ReviewTrigger.Opened or ReviewTrigger.Push))
        {
            review.Status = ReviewStatus.Superseded;
            return;
        }

        await checks.StartAsync(review, ct);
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

        if (await budget.UsedUpAsync(repo.Id, ct) is { } over) throw new BudgetUsedUpException(over);
        var prompt = await PromptAsync(review, ct);
        var (client, model, effort) = await ModelAsync(review, ct);
        await db.SaveChangesAsync(ct);

        var (repoConfig, guidelines) = await RepositoryConfigAsync(review, pull, ct);
        var ignore = new IgnoreFilter(repo.IgnorePaths, repoConfig.Ignore);
        var changed = await ChangedSinceLastReviewAsync(review, ct);
        var (batches, skipped, unchanged, paths) = await CollectAsync(repo, pull, ignore, changed, ct);
        var related = await RelatedCodeAsync(review, batches, paths, ignore, ct);

        var previous = review.DryRun ? [] : await db.Findings.Include(f => f.Review)
            .Where(f => f.Review.RepositoryId == repo.Id && f.Review.PrNumber == review.PrNumber && !f.Review.DryRun
                        && f.ReviewId != review.Id && f.Review.Status == ReviewStatus.Completed && f.Review.TextRemovedAt == null && f.State != FindingState.Fixed)
            .OrderByDescending(f => f.Id).Take(100).ToListAsync(ct);

        var rejected = await RejectedAsync(review, ct);
        var issues = batches.Count == 0 ? [] : await LinkedIssuesAsync(review, ct);

        var results = new List<ModelReview>();
        review.FilesReviewed = 0;
        var checkpoint = review.Checkpoint is null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(review.Checkpoint)!;
        double? cost = review.InputTokens > 0 ? review.CostUsd : 0;
        AiException? failure = null;
        string? usedUp = null;
        for (var i = 0; i < batches.Count; i++)
        {
            // No point in paying for the rest once a newer commit has its own review waiting.
            if (i > 0 && await IsReplacedAsync(review, ct))
            {
                review.Status = ReviewStatus.Superseded;
                return;
            }
            var request = new AiRequest(model, ReviewPrompt.BuildSystem(prompt, About(repoConfig, guidelines, batches[i])),
                ReviewPrompt.BuildUser(pull, repo.FullName, batches[i], previous, i + 1, batches.Count, review.SinceSha, unchanged,
                    RelatedTo(batches[i], related), rejected, issues), ReviewPrompt.Schema, effort);
            try
            {
                if (i > 0) usedUp ??= await budget.UsedUpAsync(repo.Id, ct);
                if (usedUp is not null && !IsSaved(request))
                {
                    skipped.AddRange(batches[i].Select(f => new SkippedFile(SkipReason.Budget, f.Diff.Path)));
                    continue;
                }
                if (failure is { Transient: true }) throw failure; // The provider is down, so the rest would fail too.
                results.Add(await AskAsync(request, ReviewPrompt.Parse));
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
        if (results.Count == 0 && usedUp is not null) throw new BudgetUsedUpException(usedUp);

        // Without a reply there is nothing to base a risk on, and "low" would read as an approval.
        review.Risk = results.Count == 0 ? null : results.Max(r => r.Risk);
        review.Summary = results.Count == 0
            ? review.SinceSha is not null && skipped.All(f => !f.Missed) ? "No reviewable files changed since the last review."
            : skipped.Any(f => f.Missed) ? "None of the changed files could be reviewed." : "There is nothing to review here. Every changed file is ignored or binary."
            : string.Join("\n\n", results.Select(r => r.Summary.Trim()));

        var reviewed = batches.SelectMany(b => b).Select(f => f.Diff.Path).Except(skipped.Select(f => f.Path)).ToHashSet();
        var resolved = results.SelectMany(r => r.Resolved ?? []).ToHashSet();
        var earlier = previous.Where(f => f.State == FindingState.Open).ToList();
        // A file that is no longer part of the pull request takes its problems with it.
        var gone = earlier.Where(f => paths?.Contains(f.Path) == false || (reviewed.Contains(f.Path) && resolved.Contains(f.Id))).ToList();
        earlier = earlier.Except(gone).ToList();
        // The model only judged what it was shown, so an open problem elsewhere still counts.
        RiskLevel? floor = earlier.Select(f => (Severity?)f.Severity).Max() switch
        {
            Severity.Critical => RiskLevel.High,
            Severity.Major => RiskLevel.Medium,
            _ => null,
        };
        if (floor is not null && !(review.Risk >= floor)) review.Risk = floor;

        var files = batches.SelectMany(b => b).ToDictionary(f => f.Diff.Path, f => f.Diff);
        var eligible = results.SelectMany(r => r.Findings)
            .Where(f => files.ContainsKey(f.Path) && f.Severity >= (repoConfig.MinSeverity ?? repo.MinSeverity))
            .OrderByDescending(f => f.Severity).ToList();
        var dropped = repo.DoubleCheck ? await DisproveAsync(eligible) : [];
        review.DroppedFindings = string.Join('\n', dropped.Select(d => $"{d.Finding.Path}: {d.Finding.Title.Trim().TrimEnd('.')}. {d.Reason}".ReplaceLineEndings(" ")));
        eligible = eligible.Except(dropped.Select(d => d.Finding), ReferenceEqualityComparer.Instance).Cast<ModelFinding>().ToList();
        // The risk was judged with the false alarms in mind.
        if (dropped.Count > 0 && review.Risk == RiskLevel.High && floor != RiskLevel.High && eligible.All(f => f.Severity < Severity.Major)) review.Risk = RiskLevel.Medium;
        foreach (var f in eligible.Take(repoConfig.MaxComments ?? repo.MaxComments))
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
            if (await IsReplacedAsync(review, ct))
            {
                review.Status = ReviewStatus.Superseded;
                return;
            }

            if (!running.Commit(review.Id)) await Task.Delay(Timeout.Infinite, ct); // Cancelled at this very moment.

            // Staying quiet when a push adds nothing new keeps busy pull requests readable.
            var quiet = review.Findings.Count == 0 && skipped.All(f => !f.Missed) && review.Trigger == ReviewTrigger.Push
                && await db.Reviews.AnyAsync(r => r.RepositoryId == repo.Id && r.PrNumber == review.PrNumber && r.GitHubReviewId != null, ct);
            if (!quiet)
                await PostAsync(review, repo, files, eligible.Count - review.Findings.Count, earlier, gone.Count, ct);
            if (gone.Count > 0) await tracker.SetStateAsync(gone, FindingState.Fixed, review.HeadSha, ct);
        }
        review.Status = ReviewStatus.Completed;

        static string Key(AiRequest request) => Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{request.Model}\0{request.Effort}\0{request.System}\0{request.User}")));

        bool IsSaved(AiRequest request) => checkpoint.ContainsKey(Key(request));

        async Task CountAsync(AiReply reply)
        {
            review.InputTokens += reply.InputTokens;
            review.OutputTokens += reply.OutputTokens;
            (review.Model, var price) = await models.PriceAsync(model, reply, ct);
            cost += price;
            review.CostUsd = cost;
        }

        async Task<List<(ModelFinding Finding, string Reason)>> DisproveAsync(List<ModelFinding> found)
        {
            var wrong = new List<(ModelFinding, string)>();
            foreach (var batch in batches)
            {
                var doubted = found.Where(f => f.Severity >= Severity.Major && batch.Any(b => b.Diff.Path == f.Path)).ToList();
                if (doubted.Count == 0) continue;
                var shown = batch.Where(b => doubted.Any(f => f.Path == b.Diff.Path)).ToList();
                var request = new AiRequest(model, SecondLook.System, SecondLook.BuildUser(shown, doubted, RelatedTo(shown, related)), SecondLook.Schema, effort);
                // Without a second opinion the finding stands.
                if (!IsSaved(request) && await budget.UsedUpAsync(repo.Id, ct) is not null) continue;
                try
                {
                    wrong.AddRange((await AskAsync(request, SecondLook.Parse)).Where(v => v.Verdict == LookVerdict.Wrong && v.Id >= 1 && v.Id <= doubted.Count)
                        .DistinctBy(v => v.Id).Select(v => (doubted[v.Id - 1], v.Reason)));
                }
                catch (AiException e) { log.LogWarning(e, "Review {ReviewId}: could not double-check findings", review.Id); }
            }
            return wrong;
        }

        async Task<T> AskAsync<T>(AiRequest request, Func<string, T> parse)
        {
            var key = Key(request);
            if (checkpoint.TryGetValue(key, out var saved)) return parse(saved);

            for (var attempt = 1; ; attempt++)
            {
                AiReply reply;
                try { reply = await client.CompleteAsync(request, ct); }
                catch (AiException e) when (e.Billed is not null)
                {
                    await CountAsync(e.Billed);
                    throw;
                }
                await CountAsync(reply);

                try
                {
                    var parsed = parse(reply.Text);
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

    /// <summary>True when a newer review of the same pull request makes this one pointless.</summary>
    private async Task<bool> IsReplacedAsync(Review review, CancellationToken ct) =>
        !review.DryRun && await db.Reviews.AnyAsync(r => r.RepositoryId == review.RepositoryId && r.PrNumber == review.PrNumber && !r.DryRun && r.Id > review.Id
            && (r.Status == ReviewStatus.Queued || r.Status == ReviewStatus.Running || r.Status == ReviewStatus.Completed), ct);

    /// <summary>
    /// After a push, finds the files that need another look: the ones that changed since the last finished review and the
    /// ones it did not get to. Null means everything, which is also what someone asking for a review gets.
    /// </summary>
    private async Task<HashSet<string>?> ChangedSinceLastReviewAsync(Review review, CancellationToken ct)
    {
        review.SinceSha = null;
        if (review.Trigger != ReviewTrigger.Push || review.DryRun) return null;
        var last = await db.Reviews.Where(r => r.RepositoryId == review.RepositoryId && r.PrNumber == review.PrNumber && !r.DryRun
                && r.Id < review.Id && r.Status == ReviewStatus.Completed)
            .OrderByDescending(r => r.Id).Select(r => new { r.HeadSha, r.SkippedFiles, r.TextRemovedAt }).FirstOrDefaultAsync(ct);
        // What it found is gone, so start over instead of building on it.
        if (last is not { TextRemovedAt: null } || await github.ListChangedSinceAsync(review.Repository, last.HeadSha, review.HeadSha, ct) is not { } changed) return null;

        review.SinceSha = last.HeadSha;
        changed.UnionWith(SkippedFile.Parse(last.SkippedFiles).Where(f => f.Pending).Select(f => f.Path));
        return changed;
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
        var (client, provider, model) = review.ComparisonId is null
            ? await models.ForAsync(review.Repository.ProviderId, review.Repository.Model, ct)
            : await models.ForAsync(review.ProviderId, review.RequestedModel, ct);
        if (review.FallbackReason is not null && await models.FallbackAsync(provider, ct) is { } fallback) (client, provider, model) = fallback;
        (review.Provider, review.ProviderKind, review.Model) = (provider, provider.Kind, model);
        return (client, model, provider.Effort);
    }

    /// <summary>
    /// Reads the repository's own settings and guidelines. They come from the base branch, because a pull request
    /// that could change them would get to choose how it is reviewed.
    /// </summary>
    private async Task<(RepositoryConfig Config, List<(string Path, string Text)> Guidelines)> RepositoryConfigAsync(Review review, GhPull pull, CancellationToken ct)
    {
        var repo = review.Repository;
        var parsed = new RepositoryConfig();
        review.Warning = null;
        if (await github.GetFileAsync(repo, RepositoryConfig.FileName, pull.Base.Sha, ct) is { } yaml)
        {
            try { parsed = RepositoryConfig.Parse(yaml); }
            catch (FormatException e) { review.Warning = $"{RepositoryConfig.FileName} is not valid and was not used. {e.Message}"; }
        }

        var guidelines = new List<(string, string)>();
        if (repo.IncludeGuidelines && !await AddAsync("AGENTS.md")) await AddAsync("CLAUDE.md");
        foreach (var path in (parsed.Guidelines ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Take(5))
        {
            if (!await AddAsync(path.Trim().TrimStart('/'))) review.Warning = $"{RepositoryConfig.FileName} lists {path} as a guideline, but it does not exist.";
        }
        return (parsed, guidelines);

        async Task<bool> AddAsync(string path)
        {
            if (guidelines.Any(g => g.Item1 == path)) return true;
            if (await github.GetFileAsync(repo, path, pull.Base.Sha, ct) is not { } text) return false;
            guidelines.Add((path, text.Length > MaxGuidelineChars ? text[..MaxGuidelineChars] : text));
            return true;
        }
    }

    private static string About(RepositoryConfig config, List<(string Path, string Text)> guidelines, List<ReviewFile> files)
    {
        var text = new StringBuilder();
        foreach (var (path, content) in guidelines) text.Append($"### {path}\n\n{content.Trim()}\n\n");
        if (!string.IsNullOrWhiteSpace(config.Instructions)) text.Append($"### Review instructions\n\n{config.Instructions.Trim()}\n\n");
        foreach (var rule in (config.Paths ?? []).Where(r => files.Any(f => IgnoreFilter.Matches(r.Path, f.Diff.Path))))
            text.Append($"### For files matching {rule.Path}\n\n{rule.Instructions.Trim()}\n\n");
        return text.ToString();
    }

    private async Task<List<RelatedCode.Use>> RelatedCodeAsync(
        Review review, List<List<ReviewFile>> batches, HashSet<string>? paths, IgnoreFilter ignore, CancellationToken ct)
    {
        if (!review.Repository.IncludeRelatedCode) return [];
        var symbols = batches.SelectMany(b => b).SelectMany(f => f.Symbols).Distinct().ToList();
        if (symbols.Count == 0) return [];

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        try
        {
            using var archive = await github.GetArchiveAsync(review.Repository, review.HeadSha, timeout.Token);
            await using var stream = await archive.Content.ReadAsStreamAsync(timeout.Token);
            return await RelatedCode.SearchAsync(stream, symbols, path => paths?.Contains(path) == true || ignore.IsIgnored(path), timeout.Token);
        }
        catch (Exception e) when (!ct.IsCancellationRequested
            && e is (GitHubException or HttpRequestException or IOException or InvalidDataException or OperationCanceledException))
        {
            // Helpful, but not worth failing a review for.
            log.LogWarning(e, "Review {ReviewId}: could not look for related code", review.Id);
            return [];
        }
    }

    private async Task<List<LinkedIssue>> LinkedIssuesAsync(Review review, CancellationToken ct)
    {
        try { return await github.ListLinkedIssuesAsync(review.Repository, review.PrNumber, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested
            && e is (GitHubException or HttpRequestException or OperationCanceledException or KeyNotFoundException or InvalidOperationException or JsonException))
        {
            // Helpful, but not worth failing a review for.
            log.LogWarning(e, "Review {ReviewId}: could not read the linked issues", review.Id);
            return [];
        }
    }

    /// <summary>Recent findings in this repository that people dismissed or voted down.</summary>
    private async Task<List<Finding>> RejectedAsync(Review review, CancellationToken ct)
    {
        var repo = review.Repository;
        if (!repo.LearnFromFeedback) return [];
        var since = DateTime.UtcNow.AddDays(-180);
        // Anyone can react on a public repository, and that must not be a way to switch off kinds of findings.
        var votes = repo.Private;
        return await db.Findings.AsNoTracking()
            .Where(f => f.Review.RepositoryId == repo.Id && f.Review.PrNumber != review.PrNumber && f.Review.QueuedAt >= since
                && !f.Review.DryRun && f.Review.Status == ReviewStatus.Completed && f.Review.TextRemovedAt == null
                && (f.State == FindingState.Dismissed || (votes && f.State == FindingState.Open && f.ThumbsDown > f.ThumbsUp)))
            .OrderByDescending(f => f.Id).Take(20).ToListAsync(ct);
    }

    private static List<RelatedCode.Use> RelatedTo(List<ReviewFile> files, List<RelatedCode.Use> related)
    {
        var symbols = files.SelectMany(f => f.Symbols).ToHashSet();
        var room = MaxRelatedChars;
        return related.Where(u => symbols.Contains(u.Symbol)).TakeWhile(u => (room -= u.Snippet.Length + u.Path.Length) >= 0).ToList();
    }

    /// <summary>Gathers the files to review and packs them into as few model calls as fit.</summary>
    private async Task<(List<List<ReviewFile>> Batches, List<SkippedFile> Skipped, List<string> Unchanged, HashSet<string>? Paths)> CollectAsync(
        Repository repo, GhPull pull, IgnoreFilter ignore, HashSet<string>? changed, CancellationToken ct)
    {
        var batches = new List<List<ReviewFile>>();
        var skipped = new List<SkippedFile>();
        var unchanged = new List<string>();
        var (room, fetched) = (0, 0);

        var all = await github.ListFilesAsync(repo, pull.Number, ct);
        // GitHub lists at most 3,000 files, and then a missing one means nothing.
        var paths = all.Count >= 3000 ? null : all.SelectMany(f => new[] { f.Filename, f.PreviousFilename }).OfType<string>().ToHashSet();
        foreach (var file in all)
        {
            if (changed?.Contains(file.Filename) == false) { unchanged.Add(file.Filename); continue; }
            if (ignore.IsIgnored(file.Filename)) { Skip(SkipReason.Ignored); continue; }
            // GitHub leaves out the patch for binary files and very large diffs. Only the second kind counts lines.
            if (file.Patch is null) { Skip(file.Additions + file.Deletions > 0 ? SkipReason.TooLarge : SkipReason.NoText); continue; }

            var diff = new DiffFile(file.Filename, file.Patch);
            string? content = null;
            // An added file is already complete in its diff. In a very large pull request, the last room is better spent on more diffs.
            if (repo.IncludeFileContext && file.Status is ("modified" or "renamed" or "changed") && batches.Count < MaxCalls && fetched++ < MaxFullFiles)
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
        return (batches, skipped, unchanged, paths);
    }

    private async Task PostAsync(Review review, Repository repo, Dictionary<string, DiffFile> files, int omitted,
        List<Finding> earlier, int fixedCount, CancellationToken ct)
    {
        var inline = review.Findings.Where(f => files[f.Path].CanComment(f.StartLine, f.Line)).ToList();
        var request = new GhCreateReview(review.HeadSha, ReviewComment.Summary(review, review.Findings, review.Findings.Except(inline).ToList(), omitted, earlier, fixedCount),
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
            request = request with { Body = ReviewComment.Summary(review, review.Findings, review.Findings, omitted, earlier, fixedCount), Comments = [] };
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
