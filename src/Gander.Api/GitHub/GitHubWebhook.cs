using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.GitHub;

public static class GitHubWebhook
{
    // GitHub caps payloads at 25 MB.
    private const int MaxBody = 25 * 1024 * 1024;

    public static void MapGitHubWebhook(this IEndpointRouteBuilder app)
    {
        app.MapPost(GitHubEndpoints.WebhookPath, async (HttpRequest request, GanderDb db, SecretProtector secrets,
            GitHubConnection connection) =>
        {
            var gitHubApp = await db.GitHubApps.AsNoTracking().SingleOrDefaultAsync();
            if (gitHubApp?.EncryptedWebhookSecret is null) return Results.NotFound();

            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer);
            var body = buffer.ToArray();
            if (!IsSignatureValid(body, secrets.Unprotect(gitHubApp.EncryptedWebhookSecret), request.Headers["X-Hub-Signature-256"]))
                return Results.Unauthorized();

            var payload = JsonSerializer.Deserialize<GhWebhookPayload>(body, GitHubClient.Json)!;
            switch (request.Headers["X-GitHub-Event"].ToString())
            {
                // Renames and default branch changes arrive as repository events.
                case "installation" or "installation_repositories" or "repository":
                    // Not tied to the request: GitHub hangs up after 10 seconds and a large sync can take longer.
                    await connection.SyncAsync(CancellationToken.None);
                    break;
            }

            return Results.Accepted();
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBody));
    }

    public static bool IsSignatureValid(byte[] body, string secret, string? header)
    {
        const string prefix = "sha256=";
        if (header is null || !header.StartsWith(prefix)) return false;
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(header[prefix.Length..]));
    }
}
