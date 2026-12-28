using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Gander.Api.GitHub;

public class GitHubException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status => status;

    /// <summary>GitHub reports rate limits as either 403 or 429.</summary>
    public bool Transient => (int)status >= 500 || status == HttpStatusCode.TooManyRequests
        || (status == HttpStatusCode.Forbidden && Message.Contains("rate limit", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Talks to GitHub as one of this instance's apps, or as one of their installations.</summary>
public class GitHubClient(HttpClient http, GanderDb db, SecretProtector secrets, IMemoryCache cache, IConfiguration config)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private const string CheckName = "Gander";
    private readonly string _api = (config["GitHub:ApiUrl"] ?? "https://api.github.com").TrimEnd('/');

    public Task<GhAppCredentials> ConvertManifestAsync(string code, CancellationToken ct) =>
        SendAsync<GhAppCredentials>(HttpMethod.Post, $"app-manifests/{Uri.EscapeDataString(code)}/conversions", null, null, ct);

    /// <summary>Checks a manually entered app id and key, returning the app they belong to.</summary>
    public async Task<GhAppInfo> VerifyAppAsync(long appId, string privateKey, CancellationToken ct)
    {
        string jwt;
        try { jwt = CreateJwt(appId, privateKey); }
        catch (Exception e) when (e is ArgumentException or CryptographicException)
        {
            throw new UserFacingException("That private key is not a valid PEM file.");
        }

        try { return await SendAsync<GhAppInfo>(HttpMethod.Get, "app", null, jwt, ct); }
        catch (GitHubException e) { throw new UserFacingException($"GitHub rejected those credentials: {e.Message}"); }
    }

    public async Task<List<GhInstallation>> ListInstallationsAsync(GitHubApp app, CancellationToken ct) =>
        await PageAsync<List<GhInstallation>, GhInstallation>("app/installations", AppJwt(app), x => x, ct);

    public async Task<List<GhRepository>> ListRepositoriesAsync(GitHubApp app, long installationId, CancellationToken ct) =>
        await PageAsync<GhInstallationRepositories, GhRepository>("installation/repositories",
            await InstallationTokenAsync(installationId, app, ct), x => x.Repositories, ct);

    public async Task<GhPull> GetPullAsync(Repository repo, int number, CancellationToken ct) =>
        await SendAsync<GhPull>(HttpMethod.Get, $"repos/{repo.FullName}/pulls/{number}", null, await TokenAsync(repo, ct), ct);

    public async Task<List<GhPull>> ListOpenPullsAsync(Repository repo, CancellationToken ct) =>
        await PageAsync<List<GhPull>, GhPull>($"repos/{repo.FullName}/pulls?state=open", await TokenAsync(repo, ct), x => x, ct);

    public async Task<List<GhFile>> ListFilesAsync(Repository repo, int number, CancellationToken ct) =>
        await PageAsync<List<GhFile>, GhFile>($"repos/{repo.FullName}/pulls/{number}/files", await TokenAsync(repo, ct), x => x, ct);

    /// <summary>Lists the files changed between two commits, or null if the second does not simply build on the first.</summary>
    public async Task<HashSet<string>?> ListChangedSinceAsync(Repository repo, string from, string to, CancellationToken ct)
    {
        const int limit = 300; // GitHub lists no more than this and does not say when it cut the list short.
        try
        {
            var comparison = await SendAsync<GhComparison>(HttpMethod.Get, $"repos/{repo.FullName}/compare/{from}...{to}", null, await TokenAsync(repo, ct), ct);
            return comparison is { Status: "ahead", Files: { Count: < limit } files } ? files.Select(f => f.Filename).ToHashSet() : null;
        }
        catch (GitHubException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return null; // A force push can leave the old commit unreachable.
        }
    }

    /// <summary>Returns a file's text at a commit, or null if it cannot be read as a file.</summary>
    public async Task<string?> GetFileAsync(Repository repo, string path, string sha, CancellationToken ct)
    {
        var escaped = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        try
        {
            using var response = await SendRawAsync(HttpMethod.Get, $"repos/{repo.FullName}/contents/{escaped}?ref={sha}", null,
                await TokenAsync(repo, ct), "application/vnd.github.raw+json", ct);
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (GitHubException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
        {
            return null;
        }
    }

    /// <summary>Starts downloading the repository at a commit as a gzipped tar file. Dispose the response when done.</summary>
    public async Task<HttpResponseMessage> GetArchiveAsync(Repository repo, string sha, CancellationToken ct) =>
        await SendRawAsync(HttpMethod.Get, $"repos/{repo.FullName}/tarball/{sha}", null, await TokenAsync(repo, ct), null, ct, HttpCompletionOption.ResponseHeadersRead);

    public async Task<GhCreatedReview> CreateReviewAsync(Repository repo, int number, GhCreateReview review, CancellationToken ct) =>
        await SendAsync<GhCreatedReview>(HttpMethod.Post, $"repos/{repo.FullName}/pulls/{number}/reviews", review, await TokenAsync(repo, ct), ct);

    /// <param name="number">The pull request, so a request to run the check again can be traced back to it.</param>
    /// <param name="result">Null leaves the check running.</param>
    public async Task<long> CreateCheckRunAsync(Repository repo, string sha, int? number, string? detailsUrl, CancellationToken ct,
        (string Conclusion, string Title, string Summary)? result = null) =>
        (await SendAsync<GhCheckRun>(HttpMethod.Post, $"repos/{repo.FullName}/check-runs", new
        {
            name = CheckName,
            head_sha = sha,
            external_id = number?.ToString(),
            details_url = detailsUrl,
            status = result is null ? "in_progress" : "completed",
            conclusion = result?.Conclusion,
            output = result is { } r ? Output(r.Title, r.Summary) : null,
        }, await TokenAsync(repo, ct), ct)).Id;

    public async Task CompleteCheckRunAsync(Repository repo, long id, string conclusion, string title, string summary, CancellationToken ct)
    {
        using var _ = await SendRawAsync(HttpMethod.Patch, $"repos/{repo.FullName}/check-runs/{id}",
            new { status = "completed", conclusion, output = Output(title, summary) }, await TokenAsync(repo, ct), null, ct);
    }

    public async Task<bool> HasCheckRunAsync(Repository repo, string sha, CancellationToken ct) =>
        (await SendAsync<GhCheckRunList>(HttpMethod.Get, $"repos/{repo.FullName}/commits/{sha}/check-runs?check_name={CheckName}", null, await TokenAsync(repo, ct), ct)).TotalCount > 0;

    private static object Output(string title, string summary) => new { title, summary = summary.Length > 60_000 ? summary[..60_000] : summary };

    public async Task<List<GhPostedReview>> ListReviewsAsync(Repository repo, int number, CancellationToken ct) =>
        await PageAsync<List<GhPostedReview>, GhPostedReview>($"repos/{repo.FullName}/pulls/{number}/reviews", await TokenAsync(repo, ct), x => x, ct);

    /// <summary>Adds a comment to the pull request's conversation.</summary>
    public async Task CommentAsync(Repository repo, int number, string body, CancellationToken ct)
    {
        using var _ = await SendRawAsync(HttpMethod.Post, $"repos/{repo.FullName}/issues/{number}/comments", new { body }, await TokenAsync(repo, ct), null, ct);
    }

    public async Task<List<GhPostedComment>> ListReviewCommentsAsync(Repository repo, int number, CancellationToken ct) =>
        await PageAsync<List<GhPostedComment>, GhPostedComment>($"repos/{repo.FullName}/pulls/{number}/comments",
            await TokenAsync(repo, ct), x => x, ct);

    public async Task ReplyToReviewCommentAsync(Repository repo, int number, long commentId, string body, CancellationToken ct)
    {
        using var _ = await SendRawAsync(HttpMethod.Post, $"repos/{repo.FullName}/pulls/{number}/comments/{commentId}/replies", new { body }, await TokenAsync(repo, ct), null, ct);
    }

    public async Task ReactToReviewCommentAsync(Repository repo, long commentId, string reaction, CancellationToken ct)
    {
        using var _ = await SendRawAsync(HttpMethod.Post, $"repos/{repo.FullName}/pulls/comments/{commentId}/reactions",
            new { content = reaction }, await TokenAsync(repo, ct), null, ct);
    }

    public async Task UpdateReviewCommentAsync(Repository repo, long commentId, string body, CancellationToken ct)
    {
        using var _ = await SendRawAsync(HttpMethod.Patch, $"repos/{repo.FullName}/pulls/comments/{commentId}", new { body }, await TokenAsync(repo, ct), null, ct);
    }

    /// <summary>Collapses the threads started by these comments. Only the GraphQL API can do this.</summary>
    public async Task ResolveThreadsAsync(Repository repo, int number, IReadOnlySet<long> commentIds, CancellationToken ct)
    {
        const string query = """
            query($owner: String!, $name: String!, $number: Int!, $after: String) {
              repository(owner: $owner, name: $name) { pullRequest(number: $number) { reviewThreads(first: 100, after: $after) {
                pageInfo { hasNextPage endCursor }
                nodes { id isResolved comments(first: 1) { nodes { databaseId } } }
              } } }
            }
            """;
        var parts = repo.FullName.Split('/');
        string? after = null;
        do
        {
            var data = await GraphQlAsync(repo, query, new { owner = parts[0], name = parts[1], number, after }, ct);
            var threads = data.GetProperty("repository").GetProperty("pullRequest").GetProperty("reviewThreads");
            foreach (var thread in threads.GetProperty("nodes").EnumerateArray())
            {
                if (thread.GetProperty("isResolved").GetBoolean()) continue;
                var first = thread.GetProperty("comments").GetProperty("nodes").EnumerateArray().FirstOrDefault();
                if (first.ValueKind != JsonValueKind.Object || first.GetProperty("databaseId") is not { ValueKind: JsonValueKind.Number } id
                    || !commentIds.Contains(id.GetInt64())) continue;
                await GraphQlAsync(repo, "mutation($id: ID!) { resolveReviewThread(input: { threadId: $id }) { thread { id } } }",
                    new { id = thread.GetProperty("id").GetString() }, ct);
            }
            var page = threads.GetProperty("pageInfo");
            after = page.GetProperty("hasNextPage").GetBoolean() ? page.GetProperty("endCursor").GetString() : null;
        } while (after is not null);
    }

    /// <summary>Lists the issues in the same repository that merging the pull request closes. Only the GraphQL API knows.</summary>
    public async Task<List<LinkedIssue>> ListLinkedIssuesAsync(Repository repo, int number, CancellationToken ct)
    {
        const string query = """
            query($owner: String!, $name: String!, $number: Int!) {
              repository(owner: $owner, name: $name) { pullRequest(number: $number) { closingIssuesReferences(first: 5) {
                nodes { number title body repository { nameWithOwner } }
              } } }
            }
            """;
        var parts = repo.FullName.Split('/');
        var data = await GraphQlAsync(repo, query, new { owner = parts[0], name = parts[1], number }, ct);
        return data.GetProperty("repository").GetProperty("pullRequest").GetProperty("closingIssuesReferences").GetProperty("nodes").EnumerateArray()
            .Where(n => n.ValueKind == JsonValueKind.Object
                // An issue in another repository may be private, and what the model says about it is posted here.
                && string.Equals(n.GetProperty("repository").GetProperty("nameWithOwner").GetString(), repo.FullName, StringComparison.OrdinalIgnoreCase))
            .Select(n => new LinkedIssue(n.GetProperty("number").GetInt32(), n.GetProperty("title").GetString() ?? "", n.GetProperty("body").GetString() ?? "")).ToList();
    }

    private async Task<JsonElement> GraphQlAsync(Repository repo, string query, object variables, CancellationToken ct)
    {
        // Enterprise Server has REST at /api/v3 and GraphQL at /api/graphql.
        var url = _api.EndsWith("/v3") ? $"{_api[..^3]}/graphql" : $"{_api}/graphql";
        using var response = await SendRawAsync(HttpMethod.Post, url, new { query, variables }, await TokenAsync(repo, ct), null, ct);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        // Failures arrive with a 200 status.
        if (result.TryGetProperty("errors", out var errors) || !result.TryGetProperty("data", out var data))
            throw new GitHubException(HttpStatusCode.UnprocessableEntity, $"GitHub returned an error: {(errors.ValueKind == JsonValueKind.Undefined ? "no data" : errors.GetRawText())}");
        return data;
    }

    public async Task ReactToCommentAsync(Repository repo, long commentId, string reaction, CancellationToken ct)
    {
        using var _ = await SendRawAsync(HttpMethod.Post, $"repos/{repo.FullName}/issues/comments/{commentId}/reactions",
            new { content = reaction }, await TokenAsync(repo, ct), null, ct);
    }

    public static string CreateJwt(long appId, string privateKey)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKey);
        // Backdated a minute to tolerate clock drift, as GitHub recommends.
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = Base64Url("""{"alg":"RS256","typ":"JWT"}"""u8);
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { iat = now - 60, exp = now + 540, iss = appId.ToString() }));
        var signature = rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{payload}.{Base64Url(signature)}";

        static string Base64Url(ReadOnlySpan<byte> bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);
    }

    private string AppJwt(GitHubApp app) => CreateJwt(app.AppId, secrets.Unprotect(app.EncryptedPrivateKey));

    private async Task<string> TokenAsync(Repository repo, CancellationToken ct)
    {
        var installation = repo.Installation
            ?? await db.Installations.AsNoTracking().SingleOrDefaultAsync(i => i.Id == repo.InstallationId, ct)
            ?? throw new UserFacingException($"The GitHub App no longer has access to {repo.FullName}.");
        return await InstallationTokenAsync(installation.GitHubId, null, ct);
    }

    /// <param name="app">The app that was installed. Null looks it up, which only works once the installation is stored.</param>
    private async Task<string> InstallationTokenAsync(long installationId, GitHubApp? app, CancellationToken ct)
    {
        var key = $"github-token:{installationId}";
        if (cache.TryGetValue(key, out string? cached)) return cached!;
        app ??= await db.GitHubApps.AsNoTracking().SingleOrDefaultAsync(a => a.Installations.Any(i => i.GitHubId == installationId), ct)
            ?? throw new UserFacingException("The GitHub App for this repository is no longer connected.");
        var token = await SendAsync<GhToken>(HttpMethod.Post, $"app/installations/{installationId}/access_tokens", null, AppJwt(app), ct);
        // Tokens last an hour. Renew early so one cannot expire in the middle of a review.
        var lifetime = token.ExpiresAt.ToUniversalTime() - DateTime.UtcNow - TimeSpan.FromMinutes(10);
        if (lifetime > TimeSpan.Zero) cache.Set(key, token.Token, lifetime);
        return token.Token;
    }

    private async Task<List<TItem>> PageAsync<TPage, TItem>(string path, string token, Func<TPage, List<TItem>> items, CancellationToken ct)
    {
        const int size = 100;
        var all = new List<TItem>();
        for (var page = 1; ; page++)
        {
            var separator = path.Contains('?') ? '&' : '?';
            var batch = items(await SendAsync<TPage>(HttpMethod.Get, $"{path}{separator}per_page={size}&page={page}", null, token, ct));
            all.AddRange(batch);
            if (batch.Count < size) return all;
        }
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, string? token, CancellationToken ct)
    {
        using var response = await SendRawAsync(method, path, body, token, null, ct);
        return (await response.Content.ReadFromJsonAsync<T>(Json, ct))!;
    }

    private async Task<HttpResponseMessage> SendRawAsync(
        HttpMethod method, string path, object? body, string? token, string? accept, CancellationToken ct,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, path.StartsWith("http") ? path : $"{_api}/{path}");
            request.Headers.Accept.ParseAdd(accept ?? "application/vnd.github+json");
            request.Headers.UserAgent.ParseAdd("gander");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);

            // Creating is not retried, because that could post the same review twice. Reading and editing can be repeated safely.
            var canRetry = (method == HttpMethod.Get || method == HttpMethod.Patch) && attempt < maxAttempts;
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, completion, ct);
            }
            catch (HttpRequestException) when (canRetry)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
                continue;
            }

            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                var retryAfter = response.Headers.RetryAfter?.Delta;
                var transient = (int)response.StatusCode >= 500 || retryAfter is { TotalSeconds: <= 60 };
                if (!canRetry || !transient)
                    throw new GitHubException(response.StatusCode, await ReadErrorAsync(response, ct));
                await Task.Delay(retryAfter ?? TimeSpan.FromSeconds(attempt), ct);
            }
        }
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        try
        {
            using var doc = JsonDocument.Parse(text);
            var message = doc.RootElement.GetProperty("message").GetString();
            var details = doc.RootElement.TryGetProperty("errors", out var errors) ? $" {errors.GetRawText()}" : "";
            return $"GitHub returned {(int)response.StatusCode}: {message}{details}";
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return $"GitHub returned {(int)response.StatusCode}.";
        }
    }
}
