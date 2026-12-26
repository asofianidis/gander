using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Auth;

public record SetupRequest(string Email, string Name, string Password, string? SetupToken);
public record LoginRequest(string Email, string Password);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
/// <param name="Password">Ignored when people can only sign in through the provider.</param>
public record CreateUserRequest(string Email, string Name, string? Password, UserRole Role);
public record SetPasswordRequest(string Password);

/// <param name="RepositoryIds">Null for all repositories, including ones added later.</param>
public record UpdateUserRequest(UserRole Role, bool CanReview, List<int>? RepositoryIds);
public record UserDto(int Id, string Email, string Name, UserRole Role, DateTime CreatedAt, bool CanReview, List<int>? RepositoryIds)
{
    public static UserDto From(User u) => new(u.Id, u.Email, u.Name, u.Role, u.CreatedAt, u.CanReview || u.Role == UserRole.Admin,
        u.AllRepositories || u.Role == UserRole.Admin ? null : u.Repositories.Select(r => r.Id).ToList());
}

public static class AuthEndpoints
{
    private const string StampClaim = "stamp";
    private static readonly PasswordHasher<User> Hasher = new();
    private static readonly SemaphoreSlim SetupLock = new(1, 1);

    // Verified when the email is unknown, so response time does not reveal which accounts exist.
    private static readonly string DummyHash = Hasher.HashPassword(null!, Guid.NewGuid().ToString());

    public static void MapAuth(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth");

        auth.MapGet("/status", async (GanderDb db, IConfiguration config, ClaimsPrincipal principal) =>
        {
            var user = principal.UserId() is { } id ? await db.Users.Include(u => u.Repositories).SingleOrDefaultAsync(u => u.Id == id) : null;
            return new
            {
                needsSetup = !await db.Users.AnyAsync(),
                setupTokenRequired = !string.IsNullOrEmpty(config["SetupToken"]),
                singleSignOn = SingleSignOn.Name(config),
                passwords = SingleSignOn.AllowsPasswords(config),
                user = user is null ? null : UserDto.From(user),
            };
        });

        auth.MapPost("/setup", async (SetupRequest req, GanderDb db, IConfiguration config, HttpContext http) =>
        {
            var expected = config["SetupToken"];
            if (!string.IsNullOrEmpty(expected) && !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(req.SetupToken ?? "")))
                throw new UserFacingException("That setup token is not correct.", 403);

            // Serialized so two concurrent requests cannot both become the first admin.
            await SetupLock.WaitAsync();
            User user;
            try
            {
                if (await db.Users.AnyAsync()) throw new UserFacingException("This instance is already set up.", 409);
                user = await AddUserAsync(db, req.Email, req.Name, req.Password, UserRole.Admin);
            }
            finally
            {
                SetupLock.Release();
            }

            await SignInAsync(http, user);
            return UserDto.From(user);
        }).RequireRateLimiting("auth");

        auth.MapPost("/login", async (LoginRequest req, GanderDb db, IConfiguration config, HttpContext http) =>
        {
            if (!SingleSignOn.AllowsPasswords(config)) throw new UserFacingException($"Sign in with {SingleSignOn.Name(config)}.", 403);
            var email = Normalize(req.Email);
            var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email);
            var result = Hasher.VerifyHashedPassword(user!, user?.PasswordHash ?? DummyHash, req.Password ?? "");
            if (user is null || result == PasswordVerificationResult.Failed)
                throw new UserFacingException("Email or password is incorrect.", 401);

            await SignInAsync(http, user);
            return UserDto.From(user);
        }).RequireRateLimiting("auth");

        auth.MapGet("/oidc", (IConfiguration config) => SingleSignOn.Name(config) is null
            ? Results.NotFound()
            : Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [SingleSignOn.Scheme])).RequireRateLimiting("auth");

        auth.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync();
            return Results.NoContent();
        });

        auth.MapPost("/password", async (ChangePasswordRequest req, GanderDb db, HttpContext http) =>
        {
            var user = await db.Users.FindAsync(http.User.UserId()) ?? throw UserFacingException.NotFound("User");
            if (Hasher.VerifyHashedPassword(user, user.PasswordHash, req.CurrentPassword) == PasswordVerificationResult.Failed)
                throw new UserFacingException("Your current password is incorrect.");
            SetPassword(user, req.NewPassword);
            await db.SaveChangesAsync();
            await SignInAsync(http, user);
            return Results.NoContent();
        }).RequireAuthorization().RequireRateLimiting("auth");
    }

    public static void MapUsers(this RouteGroupBuilder api)
    {
        api.MapGet("/users", async (GanderDb db, Access access, ClaimsPrincipal principal) =>
        {
            // Others' accounts and repositories are none of a member's business.
            var (all, me) = (access.IsAdmin, principal.UserId());
            return (await db.Users.Include(u => u.Repositories).Where(u => all || u.Id == me).OrderBy(u => u.CreatedAt).ToListAsync()).Select(UserDto.From);
        });

        api.MapPost("/users", async (CreateUserRequest req, GanderDb db, IConfiguration config) =>
            UserDto.From(await AddUserAsync(db, req.Email, req.Name, SingleSignOn.AllowsPasswords(config) ? req.Password : RandomNumberGenerator.GetHexString(64), req.Role))).WithMetadata(new Audited("Added a person"));

        api.MapPut("/users/{id:int}", async (int id, UpdateUserRequest req, GanderDb db, ClaimsPrincipal principal) =>
        {
            var user = await db.Users.Include(u => u.Repositories).SingleOrDefaultAsync(u => u.Id == id) ?? throw UserFacingException.NotFound("User");
            // Like deleting, this guarantees one admin always remains.
            if (principal.UserId() == id && req.Role != user.Role) throw new UserFacingException("You cannot change your own role.");
            (user.Role, user.CanReview, user.AllRepositories) = (req.Role, req.CanReview, req.RepositoryIds is null);
            var ids = req.RepositoryIds ?? [];
            user.Repositories = await db.Repositories.Where(r => ids.Contains(r.Id)).ToListAsync();
            await db.SaveChangesAsync();
            return UserDto.From(user);
        }).WithMetadata(new Audited("Changed what {0} may do", (db, id) => db.Users.Where(u => u.Id == id).Select(u => u.Email)));

        api.MapPost("/users/{id:int}/password", async (int id, SetPasswordRequest req, GanderDb db, ClaimsPrincipal principal) =>
        {
            // Changing your own asks for the current one.
            if (principal.UserId() == id) throw new UserFacingException("Change your own password in the form for that.");
            var user = await db.Users.FindAsync(id) ?? throw UserFacingException.NotFound("User");
            SetPassword(user, req.Password);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).WithMetadata(new Audited("Reset the password of {0}", (db, id) => db.Users.Where(u => u.Id == id).Select(u => u.Email)));

        api.MapDelete("/users/{id:int}", async (int id, GanderDb db, ClaimsPrincipal principal) =>
        {
            // Admins cannot delete themselves, which also guarantees one admin always remains.
            if (principal.UserId() == id) throw new UserFacingException("You cannot delete your own account.");
            if (await db.Users.Where(u => u.Id == id).ExecuteDeleteAsync() == 0)
                throw UserFacingException.NotFound("User");
            return Results.NoContent();
        }).WithMetadata(new Audited("Removed {0}", (db, id) => db.Users.Where(u => u.Id == id).Select(u => u.Email)));
    }

    /// <summary>The way back in when no admin can sign in. Run on the server as "reset-password EMAIL".</summary>
    /// <returns>The new password, or null if nobody has that email.</returns>
    public static async Task<string?> ResetPasswordAsync(IServiceProvider services, string email)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GanderDb>();
        email = Normalize(email);
        if (await db.Users.SingleOrDefaultAsync(u => u.Email == email) is not { } user) return null;
        var password = RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 20);
        SetPassword(user, password);
        await db.SaveChangesAsync();
        return password;
    }

    public static void SetPassword(User user, string password)
    {
        ValidatePassword(password);
        user.PasswordHash = Hasher.HashPassword(user, password);
        user.SecurityStamp = Guid.NewGuid().ToString("N");
    }

    /// <summary>Ends sessions for deleted users and changed passwords, and picks up role changes.</summary>
    public static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        var db = context.HttpContext.RequestServices.GetRequiredService<GanderDb>();
        var id = context.Principal?.UserId();
        var user = id is null ? null : await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id);
        if (user is null
            || context.Principal!.FindFirstValue(StampClaim) != user.SecurityStamp
            || !context.Principal!.IsInRole(user.Role.ToString()))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync();
        }
    }

    public static int? UserId(this ClaimsPrincipal principal) =>
        int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static async Task<User> AddUserAsync(GanderDb db, string email, string name, string? password, UserRole role)
    {
        email = Normalize(email);
        if (!System.Net.Mail.MailAddress.TryCreate(email, out _)) throw new UserFacingException("Enter a valid email address.");
        if (string.IsNullOrWhiteSpace(name)) throw new UserFacingException("Enter a name.");
        ValidatePassword(password);
        if (await db.Users.AnyAsync(u => u.Email == email)) throw new UserFacingException("That email is already in use.", 409);

        var user = new User { Email = email, Name = name.Trim(), Role = role };
        user.PasswordHash = Hasher.HashPassword(user, password!);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private static string Normalize(string? email) => (email ?? "").Trim().ToLowerInvariant();

    private static void ValidatePassword(string? password)
    {
        if (password is null || password.Length < 10) throw new UserFacingException("Use a password with at least 10 characters.");
        if (password.Length > 200) throw new UserFacingException("Use a password with at most 200 characters.");
    }

    private static Task SignInAsync(HttpContext http, User user) => http.SignInAsync(CreatePrincipal(user), new AuthenticationProperties { IsPersistent = true });

    public static ClaimsPrincipal CreatePrincipal(User user) => new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(StampClaim, user.SecurityStamp),
        ],
        CookieAuthenticationDefaults.AuthenticationScheme));
}
