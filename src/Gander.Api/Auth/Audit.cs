using System.Security.Claims;
using Gander.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Auth;

/// <summary>Records a write in the activity log when it succeeds.</summary>
/// <param name="Text">What happened, with {0} for the name of the thing it happened to.</param>
/// <param name="Name">Looks that name up from the id in the address, before a delete makes it impossible.</param>
public record Audited(string Text, Func<GanderDb, int, IQueryable<string>>? Name = null);

public static class Audit
{
    /// <summary>Marks a read that only admins may do.</summary>
    public class AdminOnly;

    public static async ValueTask<object?> FilterAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.GetEndpoint()?.Metadata.GetMetadata<Audited>() is not { } audited) return await next(context);

        var db = http.RequestServices.GetRequiredService<GanderDb>();
        var name = audited.Name is not null && int.TryParse(http.Request.RouteValues["id"]?.ToString(), out var id)
            ? await audited.Name(db, id).AsNoTracking().FirstOrDefaultAsync() : null;
        // Refusals are thrown, so getting past this line means it worked.
        var result = await next(context);
        if (result is not IStatusCodeHttpResult { StatusCode: >= 400 })
        {
            var userId = http.User.UserId();
            var who = await db.Users.Where(u => u.Id == userId).Select(u => u.Email).SingleOrDefaultAsync();
            db.AuditEntries.Add(new AuditEntry { Who = who ?? "unknown", What = string.Format(audited.Text, name ?? "something") });
            await db.SaveChangesAsync();
        }
        return result;
    }

    public static void MapAudit(this RouteGroupBuilder api)
    {
        const int pageSize = 50;
        api.MapGet("/audit", async (GanderDb db, int? page) =>
        {
            var number = Math.Max(page ?? 1, 1);
            return new
            {
                total = await db.AuditEntries.CountAsync(),
                pageSize,
                items = await db.AuditEntries.AsNoTracking().OrderByDescending(a => a.Id).Skip((number - 1) * pageSize).Take(pageSize)
                    .Select(a => new { a.Id, a.At, a.Who, a.What }).ToListAsync(),
            };
        }).WithMetadata(new AdminOnly());
    }
}
