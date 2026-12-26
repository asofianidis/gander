using Gander.Api.Auth;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.GitHub;

public record RepositorySettings(
    bool Enabled, int? PromptId, int? ProviderId, string? Model, bool ReviewOnPush, bool ReviewDrafts, bool ReviewBots,
    bool CollaboratorsOnly, bool IncludeFileContext, bool IncludeGuidelines, bool IncludeRelatedCode,
    Severity MinSeverity, int MaxComments, string? IgnorePaths, Severity? BlockOn, bool ReplyToComments, bool LearnFromFeedback, bool DoubleCheck, double? MonthlyBudgetUsd);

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
            if (req.MaxComments is < 1 or > 100) throw new UserFacingException("Max comments must be between 1 and 100.");
            if (req.MonthlyBudgetUsd is <= 0) throw new UserFacingException("The monthly budget must be more than zero. Leave it empty for no limit.");
            if (req.PromptId is { } p && !await db.Prompts.AnyAsync(x => x.Id == p)) throw UserFacingException.NotFound("Prompt");
            if (req.ProviderId is { } a && !await db.Providers.AnyAsync(x => x.Id == a)) throw UserFacingException.NotFound("Provider");

            if (req.Enabled && !repo.Enabled) repo.EnabledAt = DateTime.UtcNow;
            repo.Enabled = req.Enabled;
            repo.PromptId = req.PromptId;
            repo.ProviderId = req.ProviderId;
            // A model only makes sense for the provider it was picked from.
            repo.Model = req.ProviderId is null || string.IsNullOrWhiteSpace(req.Model) ? null : req.Model.Trim();
            repo.ReviewOnPush = req.ReviewOnPush;
            repo.ReviewDrafts = req.ReviewDrafts;
            repo.ReviewBots = req.ReviewBots;
            repo.CollaboratorsOnly = req.CollaboratorsOnly;
            repo.IncludeFileContext = req.IncludeFileContext;
            repo.IncludeGuidelines = req.IncludeGuidelines;
            repo.IncludeRelatedCode = req.IncludeRelatedCode;
            repo.MinSeverity = req.MinSeverity;
            repo.MaxComments = req.MaxComments;
            repo.BlockOn = req.BlockOn;
            repo.ReplyToComments = req.ReplyToComments;
            repo.LearnFromFeedback = req.LearnFromFeedback;
            repo.DoubleCheck = req.DoubleCheck;
            // A different budget deserves its own warnings.
            if (repo.MonthlyBudgetUsd != req.MonthlyBudgetUsd) repo.LastBudgetAlert = null;
            repo.MonthlyBudgetUsd = req.MonthlyBudgetUsd;
            repo.IgnorePaths = req.IgnorePaths?.Trim() ?? "";
            await db.SaveChangesAsync();
            return await Project(db, db.Repositories.Where(r => r.Id == id)).SingleAsync();
        }).WithMetadata(new Audited("Changed the settings of {0}", (db, id) => db.Repositories.Where(r => r.Id == id).Select(r => r.FullName)));
    }

    private static IQueryable<RepositoryDto> Project(GanderDb db, IQueryable<Repository> repositories) => repositories.AsNoTracking().Select(r => new RepositoryDto(
        r.Id, r.FullName, r.Private, r.DefaultBranch, r.InstallationId != null, r.Installation!.AccountLogin,
        db.Reviews.Count(v => v.RepositoryId == r.Id && v.ComparisonId == null), db.Reviews.Where(v => v.RepositoryId == r.Id).Max(v => (DateTime?)v.QueuedAt),
        new RepositorySettings(r.Enabled, r.PromptId, r.ProviderId, r.Model, r.ReviewOnPush, r.ReviewDrafts, r.ReviewBots,
            r.CollaboratorsOnly, r.IncludeFileContext, r.IncludeGuidelines, r.IncludeRelatedCode, r.MinSeverity, r.MaxComments, r.IgnorePaths, r.BlockOn, r.ReplyToComments, r.LearnFromFeedback, r.DoubleCheck, r.MonthlyBudgetUsd)));
}
