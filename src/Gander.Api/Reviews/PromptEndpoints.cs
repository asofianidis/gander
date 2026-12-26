using Gander.Api.Auth;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

public record PromptRequest(string Name, string? Description, string Content);
public record PromptDto(int Id, string Name, string Description, bool IsDefault, int Version, string Content, DateTime UpdatedAt, int RepositoryCount);

public static class PromptEndpoints
{
    public static void MapPrompts(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/prompts");

        group.MapGet("", async (GanderDb db) => await Project(db, db.Prompts.OrderBy(p => p.Name)).ToListAsync());
        group.MapGet("/output-rules", () => new { text = ReviewPrompt.OutputRules });
        group.MapGet("/{id:int}", (int id, GanderDb db) => GetAsync(db, id));

        group.MapGet("/{id:int}/versions", async (int id, GanderDb db) =>
            await db.PromptVersions.Where(v => v.PromptId == id).OrderByDescending(v => v.Version)
                .Select(v => new { v.Version, v.Content, v.CreatedAt }).ToListAsync());

        group.MapPost("", async (PromptRequest req, GanderDb db) =>
        {
            Validate(req);
            var prompt = new Prompt
            {
                Name = req.Name.Trim(), Description = req.Description?.Trim() ?? "",
                Versions = [new PromptVersion { Version = 1, Content = req.Content.Trim() }],
            };
            db.Prompts.Add(prompt);
            await db.SaveChangesAsync();
            return await GetAsync(db, prompt.Id);
        }).WithMetadata(new Audited("Added a prompt"));

        // Every change to the text makes a new version, so past reviews still point at what was actually used.
        group.MapPut("/{id:int}", async (int id, PromptRequest req, GanderDb db) =>
        {
            Validate(req);
            var prompt = await FindAsync(db, id);
            var current = await db.PromptVersions.SingleAsync(v => v.PromptId == id && v.Version == prompt.CurrentVersion);
            (prompt.Name, prompt.Description, prompt.UpdatedAt) = (req.Name.Trim(), req.Description?.Trim() ?? "", DateTime.UtcNow);
            if (current.Content != req.Content.Trim())
                db.PromptVersions.Add(new PromptVersion { PromptId = id, Version = ++prompt.CurrentVersion, Content = req.Content.Trim() });
            await db.SaveChangesAsync();
            return await GetAsync(db, id);
        }).WithMetadata(new Audited("Changed the prompt {0}", (db, id) => db.Prompts.Where(p => p.Id == id).Select(p => p.Name)));

        group.MapPost("/{id:int}/default", async (int id, GanderDb db) =>
        {
            await FindAsync(db, id);
            await db.Prompts.ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDefault, p => p.Id == id));
            return Results.NoContent();
        }).WithMetadata(new Audited("Made {0} the default prompt", (db, id) => db.Prompts.Where(p => p.Id == id).Select(p => p.Name)));

        group.MapDelete("/{id:int}", async (int id, GanderDb db) =>
        {
            var prompt = await FindAsync(db, id);
            if (prompt.IsDefault) throw new UserFacingException("Make another prompt the default before deleting this one.");
            db.Prompts.Remove(prompt);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).WithMetadata(new Audited("Removed the prompt {0}", (db, id) => db.Prompts.Where(p => p.Id == id).Select(p => p.Name)));
    }

    private static IQueryable<PromptDto> Project(GanderDb db, IQueryable<Prompt> prompts) => prompts.AsNoTracking().Select(p => new PromptDto(
        p.Id, p.Name, p.Description, p.IsDefault, p.CurrentVersion, p.Versions.Single(v => v.Version == p.CurrentVersion).Content, p.UpdatedAt,
        db.Repositories.Count(r => r.Enabled && (r.PromptId == p.Id || (r.PromptId == null && p.IsDefault)))));

    private static async Task<PromptDto> GetAsync(GanderDb db, int id) =>
        await Project(db, db.Prompts.Where(p => p.Id == id)).SingleOrDefaultAsync() ?? throw UserFacingException.NotFound("Prompt");

    private static async Task<Prompt> FindAsync(GanderDb db, int id) =>
        await db.Prompts.FindAsync(id) ?? throw UserFacingException.NotFound("Prompt");

    private static void Validate(PromptRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name)) throw new UserFacingException("Give the prompt a name.");
        if (string.IsNullOrWhiteSpace(req.Content)) throw new UserFacingException("The prompt is empty.");
        if (req.Content.Length > 50_000) throw new UserFacingException("Prompts can be at most 50,000 characters.");
    }
}
