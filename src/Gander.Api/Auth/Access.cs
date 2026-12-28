using System.Security.Claims;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Auth;

/// <summary>Marks a write that people who may run reviews can make without being an admin.</summary>
public class ReviewersAllowed;

/// <summary>What the signed-in person may see and do.</summary>
public class Access(GanderDb db, IHttpContextAccessor http)
{
    private ClaimsPrincipal Principal => http.HttpContext!.User;

    public bool IsAdmin => Principal.IsInRole(nameof(UserRole.Admin));

    public async Task<bool> CanWriteAsync(Endpoint? endpoint)
    {
        if (IsAdmin) return true;
        if (endpoint?.Metadata.GetMetadata<ReviewersAllowed>() is null) return false;
        var id = Principal.UserId();
        return await db.Users.AnyAsync(u => u.Id == id && u.CanReview);
    }

    /// <summary>The repositories this person can see, as a query so it can be part of a larger one.</summary>
    public IQueryable<Repository> Repositories
    {
        get
        {
            if (IsAdmin) return db.Repositories;
            var id = Principal.UserId();
            return db.Repositories.Where(r => db.Users.Any(u => u.Id == id && (u.AllRepositories || u.Repositories.Any(x => x.Id == r.Id))));
        }
    }

    public IQueryable<Review> Reviews => IsAdmin ? db.Reviews : db.Reviews.Where(r => Repositories.Any(x => x.Id == r.RepositoryId));

    /// <summary>Answers as if a review in a hidden repository did not exist.</summary>
    public async Task RequireReviewAsync(int id, CancellationToken ct)
    {
        if (!await Reviews.AnyAsync(r => r.Id == id, ct)) throw UserFacingException.NotFound("Review");
    }
}

public static class RepositoryQueries
{
    /// <summary>Narrows down to one organization or person. By name, so that it includes repositories no app can see anymore.</summary>
    public static IQueryable<Repository> OwnedBy(this IQueryable<Repository> repositories, string? owner)
    {
        if (string.IsNullOrEmpty(owner)) return repositories;
        var prefix = owner + "/";
        return repositories.Where(r => r.FullName.StartsWith(prefix));
    }
}
