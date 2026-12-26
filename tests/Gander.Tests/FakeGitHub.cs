using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Gander.Api.GitHub;

namespace Gander.Tests;

/// <summary>An in-memory stand-in for the parts of GitHub's API the app uses.</summary>
public class FakeGitHub
{
    public const string WebhookSecret = "hook-secret";
    public static readonly string PrivateKey = CreateKey();

    public List<GhRepository> Repositories { get; } = [new(100, "acme/widgets", true, "main")];
    public ConcurrentDictionary<int, GhPull> Pulls { get; } = new();
    public ConcurrentDictionary<int, List<GhFile>> Files { get; } = new();
    public ConcurrentDictionary<string, string> Contents { get; } = new();
    /// <summary>Files on the base branch, as opposed to the pull request's.</summary>
    public ConcurrentDictionary<string, string> BaseContents { get; } = new();

    /// <summary>The whole repository, for downloading as an archive.</summary>
    public ConcurrentDictionary<string, string> Archive { get; } = new();
    public ConcurrentQueue<GhCreateReview> Reviews { get; } = new();
    public ConcurrentQueue<GhPostedComment> Comments { get; } = new();

    /// <summary>Files changed between two commits, keyed "from...to". Anything else is answered as if history was rewritten.</summary>
    public ConcurrentDictionary<string, string[]> Comparisons { get; } = new();

    /// <summary>New bodies of edited comments on code, by comment id.</summary>
    public ConcurrentDictionary<long, string> Edits { get; } = new();
    public ConcurrentQueue<string> Reactions { get; } = new();
    /// <summary>Issues the pull requests close, with the repository each is in. Null makes the request fail.</summary>
    public List<(string Repository, LinkedIssue Issue)>? LinkedIssues { get; set; } = [];
    public ConcurrentQueue<string> ResolvedThreads { get; } = new();

    /// <summary>Commit and conclusion of each check run, in order. Null while in progress.</summary>
    public List<(string Sha, string? Conclusion, string? Title)> Checks { get; } = [];

    public bool ChecksDown { get; set; }

    public List<string> Events { get; } = ["pull_request", "issue_comment", "pull_request_review_comment"];

    /// <summary>What the installation may do. Without write access to checks, creating one is refused.</summary>
    public Dictionary<string, string> Permissions { get; } = new() { ["checks"] = "write" };

    /// <summary>Comments in the conversation, as opposed to on a line of code.</summary>
    public ConcurrentQueue<string> Conversation { get; } = new();

    /// <summary>Called after a review is stored and before GitHub answers.</summary>
    public Action? OnReviewStored { get; set; }

    /// <summary>Makes GitHub reject reviews that carry inline comments, as it does for lines outside the diff.</summary>
    public bool RejectInlineComments { get; set; }

    public GhPull AddPull(int number, string sha = "sha1", string author = "dev", string type = "User",
        bool draft = false, string association = "MEMBER", DateTime? createdAt = null)
    {
        var pull = new GhPull(number, $"PR {number}", "Body", "open", draft, $"https://github.com/acme/widgets/pull/{number}",
            new GhAccount(author, type, null), association, new GhRef(sha, "feature"), new GhRef("base", "main"),
            createdAt ?? DateTime.UtcNow, 3, 1);
        Pulls[number] = pull;
        return pull;
    }

    public static HttpRequestMessage Webhook(string eventName, object payload, string secret = WebhookSecret)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, GitHubClient.Json);
        var request = new HttpRequestMessage(HttpMethod.Post, GitHubEndpoints.WebhookPath) { Content = new ByteArrayContent(body) };
        request.Headers.Add("X-GitHub-Event", eventName);
        request.Headers.Add("X-Hub-Signature-256",
            "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)));
        return request;
    }

    private byte[] CreateArchive()
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest))
        using (var tar = new TarWriter(gzip))
        {
            foreach (var (path, text) in Archive)
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"acme-widgets-sha1/{path}") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
        }
        return buffer.ToArray();
    }

    private static string CreateKey()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportRSAPrivateKeyPem();
    }

    public class Handler(FakeGitHub hub) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Match m;
            if (path.StartsWith("/app-manifests/"))
                return Ok(new GhAppCredentials(7, "gander-x", "Gander x", Owner, "https://github.com/apps/gander-x", PrivateKey, WebhookSecret));
            if (path == "/app") return Ok(new GhAppInfo(1, "gander-test", "Gander test", Owner, "https://github.com/apps/gander-test"));
            if (path == "/app/installations") return Ok(new[] { new GhInstallation(10, Owner, null, hub.Permissions, hub.Events) });
            if (path.EndsWith("/access_tokens")) return Ok(new GhToken("tok", DateTime.UtcNow.AddHours(1)));
            if (path == "/installation/repositories") return Ok(new GhInstallationRepositories(hub.Repositories));
            if (path.EndsWith("/reactions"))
            {
                hub.Reactions.Enqueue((await request.Content!.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("content").GetString()!);
                return Ok(new { id = 1 });
            }
            if ((m = Regex.Match(path, "/compare/(.+)$")).Success)
                return hub.Comparisons.TryGetValue(m.Groups[1].Value, out var changed)
                    ? Ok(new GhComparison("ahead", changed.Select(f => new GhFile(f, "modified", 1, 0, null, null)).ToList()))
                    : Error(HttpStatusCode.NotFound, "Not Found");
            if (path.Contains("/tarball/"))
                return hub.Archive.IsEmpty ? Error(HttpStatusCode.NotFound, "Not Found") : new HttpResponseMessage { Content = new ByteArrayContent(hub.CreateArchive()) };
            if (path.EndsWith("/pulls")) return Ok(hub.Pulls.Values.Where(p => p.State == "open").ToList());
            if ((m = Regex.Match(path, @"/contents/(.+)$")).Success)
                return (request.RequestUri.Query == "?ref=base" ? hub.BaseContents : hub.Contents).TryGetValue(m.Groups[1].Value, out var text)
                    ? new HttpResponseMessage { Content = new StringContent(text) }
                    : Error(HttpStatusCode.NotFound, "Not Found");
            if ((m = Regex.Match(path, @"/pulls/(\d+)(/\w+)?$")).Success)
            {
                var number = int.Parse(m.Groups[1].Value);
                switch (m.Groups[2].Value)
                {
                    case "/files": return Ok(hub.Files.GetValueOrDefault(number, []));
                    case "/comments": return Ok(hub.Comments.ToList());
                    case "/reviews" when request.Method == HttpMethod.Get:
                        return Ok(hub.Reviews.Select((r, i) => new GhPostedReview(501 + i, r.Body)).ToList());
                    case "/reviews":
                        var review = (await request.Content!.ReadFromJsonAsync<GhCreateReview>(GitHubClient.Json, ct))!;
                        if (hub.RejectInlineComments && review.Comments.Count > 0)
                            return Error(HttpStatusCode.UnprocessableEntity, "Line could not be resolved");
                        hub.Reviews.Enqueue(review);
                        foreach (var c in review.Comments)
                            hub.Comments.Enqueue(new GhPostedComment(1000 + hub.Comments.Count, c.Body, new GhReactions(0, 0)));
                        hub.OnReviewStored?.Invoke();
                        return Ok(new GhCreatedReview(500 + hub.Reviews.Count));
                    default:
                        return hub.Pulls.TryGetValue(number, out var pull) ? Ok(pull) : Error(HttpStatusCode.NotFound, "Not Found");
                }
            }

            if ((m = Regex.Match(path, @"/pulls/comments/(\d+)$")).Success && request.Method == HttpMethod.Patch)
            {
                hub.Edits[long.Parse(m.Groups[1].Value)] = (await request.Content!.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("body").GetString()!;
                return Ok(new { id = 1 });
            }
            if ((m = Regex.Match(path, @"/commits/(\w+)/check-runs$")).Success)
                lock (hub.Checks) return Ok(new GhCheckRunList(hub.Checks.Count(c => c.Sha == m.Groups[1].Value)));
            if ((m = Regex.Match(path, @"/check-runs(?:/(\d+))?$")).Success)
            {
                if (hub.ChecksDown) return Error(HttpStatusCode.BadGateway, "Down");
                if (hub.Permissions["checks"] != "write") return Error(HttpStatusCode.Forbidden, "Resource not accessible by integration");
                var run = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                lock (hub.Checks)
                {
                    if (request.Method == HttpMethod.Post)
                    {
                        var done = run.GetProperty("status").GetString() == "completed";
                        hub.Checks.Add((run.GetProperty("head_sha").GetString()!, done ? run.GetProperty("conclusion").GetString() : null,
                            done ? run.GetProperty("output").GetProperty("title").GetString() : null));
                        return Ok(new GhCheckRun(hub.Checks.Count));
                    }
                    var index = int.Parse(m.Groups[1].Value) - 1;
                    hub.Checks[index] = (hub.Checks[index].Sha, run.GetProperty("conclusion").GetString(), run.GetProperty("output").GetProperty("title").GetString());
                    return Ok(new { id = 1 });
                }
            }
            if ((m = Regex.Match(path, @"/comments/(\d+)/replies$")).Success)
            {
                var body = (await request.Content!.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("body").GetString()!;
                hub.Comments.Enqueue(new GhPostedComment(5000 + hub.Comments.Count, body, null, long.Parse(m.Groups[1].Value), new GhAccount("gander[bot]", "Bot", null)));
                return Ok(new { id = 1 });
            }
            if (path == "/graphql")
            {
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                if (body.GetProperty("query").GetString()!.StartsWith("mutation"))
                {
                    hub.ResolvedThreads.Enqueue(body.GetProperty("variables").GetProperty("id").GetString()!);
                    return Ok(new { data = new { } });
                }
                if (body.GetProperty("query").GetString()!.Contains("closingIssuesReferences"))
                    return hub.LinkedIssues is null ? Ok(new { errors = new[] { new { message = "No." } } }) : new HttpResponseMessage
                    {
                        Content = JsonContent.Create(new { data = new { repository = new { pullRequest = new { closingIssuesReferences = new { nodes = hub.LinkedIssues
                            .Select(i => new { number = i.Issue.Number, title = i.Issue.Title, body = i.Issue.Body, repository = new { nameWithOwner = i.Repository } }) } } } } }),
                    };
                var nodes = hub.Comments.Select(c => new { id = $"T{c.Id}", isResolved = false, comments = new { nodes = new[] { new { databaseId = c.Id } } } });
                return new HttpResponseMessage
                {
                    Content = JsonContent.Create(new { data = new { repository = new { pullRequest = new { reviewThreads = new { pageInfo = new { hasNextPage = false, endCursor = "" }, nodes } } } } }),
                };
            }

            if (Regex.IsMatch(path, @"/issues/\d+/comments$"))
            {
                hub.Conversation.Enqueue((await request.Content!.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("body").GetString()!);
                return Ok(new { id = 1 });
            }

            return Error(HttpStatusCode.NotFound, $"Unexpected request: {path}");
        }

        private static GhAccount Owner => new("acme", "Organization", null);
        private static HttpResponseMessage Ok(object value) => new() { Content = JsonContent.Create(value, value.GetType(), options: GitHubClient.Json) };
        private static HttpResponseMessage Error(HttpStatusCode status, string message) =>
            new(status) { Content = JsonContent.Create(new { message }) };
    }
}
