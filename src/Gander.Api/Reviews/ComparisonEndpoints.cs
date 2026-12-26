using Gander.Api.Auth;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <param name="PromptId">Null uses the repository's prompt.</param>
/// <param name="ProviderId">Null uses the repository's provider and model.</param>
public record VariantRequest(int? PromptId, int? ProviderId, string? Model);
public record ComparisonRequest(int RepositoryId, List<int> PrNumbers, VariantRequest A, VariantRequest B);

public record ComparisonListItem(int Id, string Repository, DateTime CreatedAt, int PullRequests, int Unfinished, string A, string B);
public record VariantDto(string? Prompt, int? PromptVersion, string? Model);

/// <param name="Shared">The other variant raised the same problem.</param>
public record ComparedFinding(string Path, int? Line, Severity Severity, FindingCategory Category, string Title, string Body, bool Shared);
public record ComparedReview(
    int Id, ReviewStatus Status, string? Error, RiskLevel? Risk, double? CostUsd, double? Seconds, long InputTokens, long OutputTokens, List<ComparedFinding> Findings);
public record ComparedPull(int PrNumber, string PrTitle, string PrUrl, ComparedReview A, ComparedReview B);
public record ComparisonDetail(int Id, string Repository, DateTime CreatedAt, VariantDto A, VariantDto B, List<ComparedPull> Pulls);

/// <summary>Runs two prompts or models on the same pull requests, without posting anything.</summary>
public static class ComparisonEndpoints
{
    private const int MaxPulls = 10;
    // Models rarely agree on the exact line of a problem.
    private const int NearbyLines = 3;

    public static void MapComparisons(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/comparisons");

        group.MapGet("", async (GanderDb db, Access access) =>
        {
            var comparisons = await db.Comparisons.AsNoTracking().Where(c => access.Repositories.Any(r => r.Id == c.RepositoryId))
                .Include(c => c.Repository).Include(c => c.Reviews).ThenInclude(r => r.Prompt).AsSplitQuery()
                .OrderByDescending(c => c.Id).Take(100).ToListAsync();
            return comparisons.Select(c => new ComparisonListItem(c.Id, c.Repository.FullName, c.CreatedAt, c.Reviews.Select(r => r.PrNumber).Distinct().Count(),
                c.Reviews.Count(r => r.Status is ReviewStatus.Queued or ReviewStatus.Running), Label(c, Variant.A), Label(c, Variant.B)));

            static string Label(Comparison c, Variant variant)
            {
                var v = Describe(c, variant);
                return $"{v.Prompt ?? "Deleted prompt"}, {v.Model}";
            }
        });

        group.MapGet("/{id:int}", async (int id, GanderDb db, Access access) =>
        {
            var c = await db.Comparisons.AsNoTracking().Where(c => access.Repositories.Any(r => r.Id == c.RepositoryId))
                .Include(x => x.Repository).Include(x => x.Reviews).ThenInclude(r => r.Prompt).Include(x => x.Reviews).ThenInclude(r => r.Findings).AsSplitQuery()
                .SingleOrDefaultAsync(x => x.Id == id) ?? throw UserFacingException.NotFound("Comparison");
            return new ComparisonDetail(c.Id, c.Repository.FullName, c.CreatedAt, Describe(c, Variant.A), Describe(c, Variant.B),
                c.Reviews.GroupBy(r => r.PrNumber).OrderByDescending(g => g.Key).Select(g =>
                {
                    var (a, b) = (g.Single(r => r.Variant == Variant.A), g.Single(r => r.Variant == Variant.B));
                    var shared = Match(a.Findings, b.Findings);
                    return new ComparedPull(g.Key, a.PrTitle, a.PrUrl, ToDto(a, shared), ToDto(b, shared));
                }).ToList());
        });

        group.MapPost("", async (ComparisonRequest req, GanderDb db, Access access, GitHubClient github, ReviewQueue queue, SpendBudget budget, CancellationToken ct) =>
        {
            var repo = await access.Repositories.Include(r => r.Installation).SingleOrDefaultAsync(r => r.Id == req.RepositoryId, ct)
                ?? throw UserFacingException.NotFound("Repository");
            var numbers = req.PrNumbers?.Distinct().ToList() ?? [];
            if (numbers.Count is 0 or > MaxPulls) throw new UserFacingException($"Choose 1 to {MaxPulls} pull requests.");
            if (await budget.UsedUpAsync(repo.Id, ct) is { } over) throw new UserFacingException(over);
            var (a, b) = (await ResolveAsync(req.A), await ResolveAsync(req.B));
            if (a == b) throw new UserFacingException("Both sides are the same. Change the prompt or the model on one of them.");

            // Everything is checked before anything is queued, so a typo does not leave half a comparison.
            var pulls = new List<GhPull>();
            foreach (var number in numbers)
            {
                try { pulls.Add(await github.GetPullAsync(repo, number, ct)); }
                catch (GitHubException e) when (e.Status == System.Net.HttpStatusCode.NotFound) { throw UserFacingException.NotFound($"Pull request #{number}"); }
                catch (GitHubException e) { throw new UserFacingException(e.Message, 502); }
            }
            return new { Id = await queue.EnqueueComparisonAsync(repo, pulls, a, b, ct) };

            async Task<ComparedSetup> ResolveAsync(VariantRequest v)
            {
                var promptId = v.PromptId ?? repo.PromptId;
                var prompt = await db.Prompts.SingleOrDefaultAsync(p => promptId == null ? p.IsDefault : p.Id == promptId, ct) ?? throw UserFacingException.NotFound("Prompt");
                var (providerId, model) = v.ProviderId is null ? (repo.ProviderId, repo.Model) : (v.ProviderId, v.Model);
                var provider = await db.Providers.SingleOrDefaultAsync(p => providerId == null ? p.IsDefault : p.Id == providerId, ct)
                    ?? throw new UserFacingException("Add an AI provider before running reviews.");
                return new ComparedSetup(prompt.Id, provider.Id, providerId is null || string.IsNullOrWhiteSpace(model) ? provider.DefaultModel : model.Trim());
            }
        }).WithMetadata(new Audited("Started a comparison")).WithMetadata(new ReviewersAllowed());
    }

    /// <summary>Pairs up findings about the same place. Each is used once, so two on one line do not both match a single one.</summary>
    public static HashSet<Finding> Match(IEnumerable<Finding> a, IEnumerable<Finding> b)
    {
        var shared = new HashSet<Finding>(ReferenceEqualityComparer.Instance);
        var left = b.ToList();
        foreach (var f in a)
        {
            var twin = left.Where(o => o.Path == f.Path && (o.Line == f.Line || Math.Abs((o.Line - f.Line) ?? int.MaxValue) <= NearbyLines))
                .OrderBy(o => o.Category == f.Category ? 0 : 1).ThenBy(o => Math.Abs((o.Line - f.Line) ?? 0)).FirstOrDefault();
            if (twin is null) continue;
            left.Remove(twin);
            shared.Add(f);
            shared.Add(twin);
        }
        return shared;
    }

    private static VariantDto Describe(Comparison c, Variant variant) =>
        c.Reviews.Where(r => r.Variant == variant).Select(r => new VariantDto(r.Prompt?.Name, r.PromptVersion, r.RequestedModel)).First();

    private static ComparedReview ToDto(Review r, HashSet<Finding> shared) => new(
        r.Id, r.Status, r.Error, r.Risk, r.CostUsd, (r.CompletedAt - r.StartedAt)?.TotalSeconds, r.InputTokens, r.OutputTokens,
        r.Findings.OrderByDescending(f => f.Severity).ThenBy(f => f.Path).ThenBy(f => f.Line)
            .Select(f => new ComparedFinding(f.Path, f.Line, f.Severity, f.Category, f.Title, f.Body, shared.Contains(f))).ToList());
}
