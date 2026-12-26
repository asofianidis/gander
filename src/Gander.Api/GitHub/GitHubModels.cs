namespace Gander.Api.GitHub;

// Subsets of GitHub's REST payloads. Names map to snake_case.

public record GhAccount(string Login, string Type, string? AvatarUrl);
public record GhAppInfo(long Id, string Slug, string Name, GhAccount Owner, string HtmlUrl);
public record GhAppCredentials(long Id, string Slug, string Name, GhAccount Owner, string HtmlUrl, string Pem, string? WebhookSecret);
public record GhInstallation(long Id, GhAccount Account, DateTime? SuspendedAt,
    Dictionary<string, string>? Permissions = null, List<string>? Events = null);
public record GhCheckRun(long Id);
public record GhCheckRunList(int TotalCount);
public record GhRepository(long Id, string FullName, bool Private, string? DefaultBranch);
public record GhInstallationRepositories(List<GhRepository> Repositories);
public record GhToken(string Token, DateTime ExpiresAt);

public record GhRef(string Sha, string Ref);
public record GhPull(
    int Number, string Title, string? Body, string State, bool Draft, string HtmlUrl, GhAccount? User,
    string AuthorAssociation, GhRef Head, GhRef Base, DateTime CreatedAt, int Additions, int Deletions, DateTime? MergedAt = null)
{
    /// <summary>GitHub sends no user for deleted accounts, and shows them as "ghost".</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Author => User?.Login ?? "ghost";
}
public record GhFile(string Filename, string Status, int Additions, int Deletions, string? Patch, string? PreviousFilename);

public record GhComparison(string Status, List<GhFile>? Files);

public record GhReviewComment(string Path, int Line, string Side, string Body, int? StartLine, string? StartSide);
public record GhCreateReview(string CommitId, string Body, string Event, List<GhReviewComment> Comments);
public record GhCreatedReview(long Id);
public record GhPostedReview(long Id, string? Body);
public record GhReactions([property: System.Text.Json.Serialization.JsonPropertyName("+1")] int PlusOne,
    [property: System.Text.Json.Serialization.JsonPropertyName("-1")] int MinusOne);
public record GhPostedComment(long Id, string Body, GhReactions? Reactions, long? InReplyToId = null, GhAccount? User = null);

/// <summary>An issue a pull request says it closes.</summary>
public record LinkedIssue(int Number, string Title, string Body);
public record GhIssue(int Number, System.Text.Json.JsonElement? PullRequest);
public record GhIssueComment(long Id, string Body, string AuthorAssociation, GhAccount? User, long? InReplyToId = null);
public record GhWebhookPayload(
    string? Action, GhRepository? Repository, GhPull? PullRequest, GhIssue? Issue, GhIssueComment? Comment,
    GhCheckEvent? CheckRun = null, GhCheckEvent? CheckSuite = null, GhMergeGroup? MergeGroup = null, GhAccount? Sender = null);

/// <param name="ExternalId">The pull request's number, on checks made by <see cref="GitHubClient.CreateCheckRunAsync"/>.</param>
/// <param name="PullRequests">Empty for forks.</param>
public record GhCheckEvent(string HeadSha, string? ExternalId = null, List<GhPullNumber>? PullRequests = null);
public record GhPullNumber(int Number);
public record GhMergeGroup(string HeadSha);
