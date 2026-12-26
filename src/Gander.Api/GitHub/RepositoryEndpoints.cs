using Gander.Api.Auth;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.GitHub;

public record RepositorySettings(
    bool Enabled, int? PromptId, int? ProviderId, string? Model, bool ReviewOnPush, bool ReviewDrafts, bool ReviewBots,
    bool CollaboratorsOnly, bool IncludeFileContext, bool IncludeGuidelines, bool IncludeRelatedCode,
    Severity MinSeverity, int MaxComments, string? IgnorePaths, Severity? BlockOn, bool ReplyToComments, bool LearnFromFeedback, bool DoubleCheck, double? MonthlyBudgetUsd)
{
    public static RepositorySettings From(Repository r) => new(r.Enabled, r.PromptId, r.ProviderId, r.Model, r.ReviewOnPush, r.ReviewDrafts, r.ReviewBots,
        r.CollaboratorsOnly, r.IncludeFileContext, r.IncludeGuidelines, r.IncludeRelatedCode, r.MinSeverity, r.MaxComments, r.IgnorePaths, r.BlockOn,
        r.ReplyToComments, r.LearnFromFeedback, r.DoubleCheck, r.MonthlyBudgetUsd);

    public void ApplyTo(Repository repo)
    {
        if (Enabled && !repo.Enabled) repo.EnabledAt = DateTime.UtcNow;
        repo.Enabled = Enabled;
        repo.PromptId = PromptId;
        repo.ProviderId = ProviderId;
        // A model only makes sense for the provider it was picked from.
        repo.Model = ProviderId is null || string.IsNullOrWhiteSpace(Model) ? null : Model.Trim();
        repo.ReviewOnPush = ReviewOnPush;
        repo.ReviewDrafts = ReviewDrafts;
        repo.ReviewBots = ReviewBots;
        repo.CollaboratorsOnly = CollaboratorsOnly;
        repo.IncludeFileContext = IncludeFileContext;
        repo.IncludeGuidelines = IncludeGuidelines;
        repo.IncludeRelatedCode = IncludeRelatedCode;
        repo.MinSeverity = MinSeverity;
        repo.MaxComments = MaxComments;
        repo.IgnorePaths = IgnorePaths?.Trim() ?? "";
        repo.BlockOn = BlockOn;
        repo.ReplyToComments = ReplyToComments;
        repo.LearnFromFeedback = LearnFromFeedback;
        repo.DoubleCheck = DoubleCheck;
        // A different budget deserves its own warnings.
        if (repo.MonthlyBudgetUsd != MonthlyBudgetUsd) repo.LastBudgetAlert = null;
        repo.MonthlyBudgetUsd = MonthlyBudgetUsd;
    }
}

/// <param name="Enabled">Null leaves it as it is.</param>
/// <param name="UseDefaults">Replaces everything else with the settings for new repositories.</param>
public record BulkRequest(List<int>? Ids, bool? Enabled, bool UseDefaults);

public record RepositoryDto(
    int Id, string FullName, bool Private, string DefaultBranch, bool Accessible, string? AccountLogin,
    int ReviewCount, DateTime? LastReviewAt, RepositorySettings Settings);

public static class RepositoryEndpoints
{
    public static void MapRepositories(this RouteGroupBuilder api)
    {
        api.MapGet("/repositories", (GanderDb db, Access access) => Project(db, access.Repositories.OrderBy(r => r.FullName)).ToListAsync());

        api.MapGet("/repositories/{id:int}", async (int id, GanderDb db, Access access) =>
            await Project(db, access.Repositories.Where(r => r.Id == id)).SingleOrDefaultAsync() ?? throw UserFacingException.NotFound("Repository"));

        api.MapPut("/repositories/{id:int}", async (int id, RepositorySettings req, GanderDb db) =>
        {
            var repo = await db.Repositories.FindAsync(id) ?? throw UserFacingException.NotFound("Repository");
            await ValidateAsync(req, db);
            req.ApplyTo(repo);
            await db.SaveChangesAsync();
            return await Project(db, db.Repositories.Where(r => r.Id == id)).SingleAsync();
        }).WithMetadata(new Audited("Changed the settings of {0}", (db, id) => db.Repositories.Where(r => r.Id == id).Select(r => r.FullName)));

        api.MapPost("/repositories/bulk", async (BulkRequest req, GanderDb db) =>
        {
            var ids = req.Ids ?? [];
            var chosen = await db.Repositories.Where(r => ids.Contains(r.Id) && r.InstallationId != null).ToListAsync();
            var defaults = req.UseDefaults ? await RepositoryDefaults.GetAsync(db, default) : null;
            foreach (var repo in chosen)
            {
                var current = RepositorySettings.From(repo);
                // Turning reviews on is a separate decision, and so is letting outsiders spend money.
                var next = defaults is null ? current : defaults with { CollaboratorsOnly = defaults.CollaboratorsOnly || (!repo.Private && current.CollaboratorsOnly) };
                (next with { Enabled = req.Enabled ?? current.Enabled }).ApplyTo(repo);
            }
            await db.SaveChangesAsync();
            return new { changed = chosen.Count };
        }).WithMetadata(new Audited("Changed several repositories at once"));

        api.MapGet("/repository-defaults", (GanderDb db, CancellationToken ct) => RepositoryDefaults.GetAsync(db, ct));

        api.MapPut("/repository-defaults", async (RepositorySettings req, GanderDb db) =>
        {
            await ValidateAsync(req, db);
            await RepositoryDefaults.SaveAsync(db, req);
            return req;
        }).WithMetadata(new Audited("Changed the settings for new repositories"));
    }

    private static async Task ValidateAsync(RepositorySettings req, GanderDb db)
    {
        if (req.MaxComments is < 1 or > 100) throw new UserFacingException("Max comments must be between 1 and 100.");
        if (req.MonthlyBudgetUsd is <= 0) throw new UserFacingException("The monthly budget must be more than zero. Leave it empty for no limit.");
        if (req.PromptId is { } p && !await db.Prompts.AnyAsync(x => x.Id == p)) throw UserFacingException.NotFound("Prompt");
        if (req.ProviderId is { } a && !await db.Providers.AnyAsync(x => x.Id == a)) throw UserFacingException.NotFound("Provider");
    }

    private static IQueryable<RepositoryDto> Project(GanderDb db, IQueryable<Repository> repositories) => repositories.AsNoTracking().Select(r => new RepositoryDto(
        r.Id, r.FullName, r.Private, r.DefaultBranch, r.InstallationId != null, r.Installation!.AccountLogin,
        db.Reviews.Count(v => v.RepositoryId == r.Id && v.ComparisonId == null), db.Reviews.Where(v => v.RepositoryId == r.Id).Max(v => (DateTime?)v.QueuedAt),
        new RepositorySettings(r.Enabled, r.PromptId, r.ProviderId, r.Model, r.ReviewOnPush, r.ReviewDrafts, r.ReviewBots,
            r.CollaboratorsOnly, r.IncludeFileContext, r.IncludeGuidelines, r.IncludeRelatedCode, r.MinSeverity, r.MaxComments, r.IgnorePaths, r.BlockOn, r.ReplyToComments, r.LearnFromFeedback, r.DoubleCheck, r.MonthlyBudgetUsd)));
}
