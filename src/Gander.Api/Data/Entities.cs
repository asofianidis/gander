namespace Gander.Api.Data;

public enum UserRole { Admin, Member }
public enum ProviderKind { Anthropic, OpenAI, Bedrock }
public enum ReviewTrigger { Opened, Push, Command, Manual }
public enum ReviewStatus { Queued, Running, Completed, Failed, Superseded, Cancelled, Skipped }
/// <summary>The two sides of a comparison.</summary>
public enum Variant { A, B }
public enum AlertService { Slack, Teams }
public enum FindingState { Open, Fixed, Dismissed }
public enum RiskLevel { Low, Medium, High }

/// <summary>Ordered from least to most severe so it can be compared against a threshold.</summary>
public enum Severity { Nit, Minor, Major, Critical }
public enum FindingCategory { Bug, Security, Performance, Reliability, Maintainability, Testing, Documentation, Style }

public class User
{
    public int Id { get; set; }
    public required string Email { get; set; }
    public required string Name { get; set; }
    public string PasswordHash { get; set; } = "";
    public UserRole Role { get; set; }

    /// <summary>Lets a member start and cancel reviews and update findings. Admins always can.</summary>
    public bool CanReview { get; set; }

    /// <summary>When false, a member only sees the repositories listed. Admins see everything.</summary>
    public bool AllRepositories { get; set; } = true;
    public List<Repository> Repositories { get; set; } = [];

    /// <summary>Changes whenever the password does, which signs out every other session.</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Single row of instance-wide settings.</summary>
public class InstanceSettings
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    public string? PublicUrl { get; set; }
    public bool PollingEnabled { get; set; }
    public int PollIntervalMinutes { get; set; } = 5;

    /// <summary>Null means no limit.</summary>
    public double? MonthlyBudgetUsd { get; set; }

    /// <summary>What new repositories start out with, as JSON. Null uses the built-in values.</summary>
    public string? RepositoryDefaults { get; set; }

    /// <summary>Days before the text of a review is removed. Null keeps it.</summary>
    public int? RetentionDays { get; set; }

    /// <summary>Null means alerts are off.</summary>
    public AlertService? AlertService { get; set; }
    public string? EncryptedAlertUrl { get; set; }
    public bool AlertOnCritical { get; set; } = true;
    public bool AlertOnFailure { get; set; } = true;
    public bool AlertOnBudget { get; set; } = true;

    /// <summary>Why the last alert was not delivered. Null when it was.</summary>
    public string? AlertError { get; set; }

    /// <summary>Month and percentage of the last budget alert, such as "2026-12 80", so each is sent once.</summary>
    public string? LastBudgetAlert { get; set; }
}

/// <summary>A GitHub App this instance acts as. There can be several, usually one for each organization.</summary>
public class GitHubApp
{
    public int Id { get; set; }
    public long AppId { get; set; }
    public required string Slug { get; set; }
    public required string Name { get; set; }
    public required string OwnerLogin { get; set; }
    public required string HtmlUrl { get; set; }
    public required string EncryptedPrivateKey { get; set; }
    public string? EncryptedWebhookSecret { get; set; }
    public bool WebhookActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<Installation> Installations { get; set; } = [];
}

public class Installation
{
    public int Id { get; set; }
    public int GitHubAppId { get; set; }
    public GitHubApp GitHubApp { get; set; } = null!;
    public long GitHubId { get; set; }
    public required string AccountLogin { get; set; }
    public required string AccountType { get; set; }
    public string? AvatarUrl { get; set; }
    public bool Suspended { get; set; }

    /// <summary>What the app still needs to be allowed, as of the last sync. Empty when nothing is missing or that is unknown.</summary>
    public string MissingAccess { get; set; } = "";
    public List<Repository> Repositories { get; set; } = [];
}

public class Repository
{
    public int Id { get; set; }
    public long GitHubId { get; set; }

    /// <summary>Null once the app loses access. The row stays so review history survives.</summary>
    public int? InstallationId { get; set; }
    public Installation? Installation { get; set; }
    public required string FullName { get; set; }
    public bool Private { get; set; }
    public string DefaultBranch { get; set; } = "main";

    public bool Enabled { get; set; }
    public DateTime? EnabledAt { get; set; }

    public int? PromptId { get; set; }
    public Prompt? Prompt { get; set; }
    public int? ProviderId { get; set; }
    public AiProvider? Provider { get; set; }
    public string? Model { get; set; }

    public bool ReviewOnPush { get; set; } = true;
    public bool ReviewDrafts { get; set; }
    public bool ReviewBots { get; set; }
    public bool CollaboratorsOnly { get; set; }
    public bool IncludeFileContext { get; set; } = true;

    /// <summary>Adds AGENTS.md or CLAUDE.md to the prompt.</summary>
    public bool IncludeGuidelines { get; set; } = true;

    /// <summary>Looks up code elsewhere in the repository that uses what the pull request changes.</summary>
    public bool IncludeRelatedCode { get; set; } = true;
    public Severity MinSeverity { get; set; } = Severity.Minor;
    public int MaxComments { get; set; } = 20;

    /// <summary>Fails the check on GitHub while a finding at least this severe is open. Null never does.</summary>
    public Severity? BlockOn { get; set; }

    /// <summary>Tells the model which kinds of findings people here rejected.</summary>
    public bool LearnFromFeedback { get; set; } = true;

    /// <summary>Has the model try to disprove major and critical findings before they are posted.</summary>
    public bool DoubleCheck { get; set; }

    /// <summary>On top of the budget for everything. Null means no limit of its own.</summary>
    public double? MonthlyBudgetUsd { get; set; }

    /// <summary>As in <see cref="InstanceSettings.LastBudgetAlert"/>.</summary>
    public string? LastBudgetAlert { get; set; }

    /// <summary>Answers people who reply to a finding.</summary>
    public bool ReplyToComments { get; set; } = true;

    /// <summary>Newline-separated globs.</summary>
    public string IgnorePaths { get; set; } = "";
}

public class Prompt
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public bool IsDefault { get; set; }
    public int CurrentVersion { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<PromptVersion> Versions { get; set; } = [];
}

public class PromptVersion
{
    public int Id { get; set; }
    public int PromptId { get; set; }
    public int Version { get; set; }
    public required string Content { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class AiProvider
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public ProviderKind Kind { get; set; }
    public bool IsDefault { get; set; }
    public required string DefaultModel { get; set; }

    /// <summary>API key, or the AWS secret access key. Null for Bedrock on the default credential chain.</summary>
    public string? EncryptedSecret { get; set; }
    public string? EncryptedSessionToken { get; set; }
    public string? AwsAccessKeyId { get; set; }
    public string? Region { get; set; }
    public string? BaseUrl { get; set; }

    /// <summary>Reasoning effort for providers that support it. Null leaves the model's own default.</summary>
    public string? Effort { get; set; }

    /// <summary>Takes over, with its default model, when this one fails. Its own backup is not used after that.</summary>
    public int? FallbackProviderId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>USD per million tokens, used to estimate review cost.</summary>
public class ModelPrice
{
    public int Id { get; set; }
    public required string Model { get; set; }
    public double InputPerMillion { get; set; }
    public double OutputPerMillion { get; set; }
}

public class Review
{
    public int Id { get; set; }
    public int RepositoryId { get; set; }
    public Repository Repository { get; set; } = null!;

    public int PrNumber { get; set; }
    public required string PrTitle { get; set; }
    public required string PrAuthor { get; set; }
    public required string PrUrl { get; set; }
    public required string HeadSha { get; set; }

    /// <summary>Set when only files changed since this commit were reviewed, because the rest already had been.</summary>
    public string? SinceSha { get; set; }
    public int Additions { get; set; }
    public int Deletions { get; set; }
    public int FilesReviewed { get; set; }
    public int FilesSkipped { get; set; }

    /// <summary>One "reason, tab, path" line for each file left out. See <see cref="Reviews.SkippedFile"/>.</summary>
    public string SkippedFiles { get; set; } = "";

    public ReviewTrigger Trigger { get; set; }

    /// <summary>Who asked for it: a name here, or a login on GitHub. Null when it started by itself.</summary>
    public string? RequestedBy { get; set; }
    public ReviewStatus Status { get; set; }

    /// <summary>Runs the model but posts nothing to GitHub. Used to try out prompts.</summary>
    public bool DryRun { get; set; }

    public int? PromptId { get; set; }
    public Prompt? Prompt { get; set; }
    public int? PromptVersion { get; set; }
    public int? ProviderId { get; set; }
    public AiProvider? Provider { get; set; }
    public ProviderKind? ProviderKind { get; set; }

    /// <summary>Why the backup provider is doing this instead of the one that was chosen. Null when it is not.</summary>
    public string? FallbackReason { get; set; }
    public string? Model { get; set; }

    /// <summary>Set when this is one half of a comparison, which also picks the provider and model instead of the repository.</summary>
    public int? ComparisonId { get; set; }
    public Variant? Variant { get; set; }
    public string? RequestedModel { get; set; }

    public string? Summary { get; set; }
    public RiskLevel? Risk { get; set; }
    public string? Error { get; set; }

    /// <summary>Something that did not stop the review but should be fixed, such as an invalid configuration file.</summary>
    public string? Warning { get; set; }
    /// <summary>Findings a second look showed to be wrong, one "path: title. reason" on each line.</summary>
    public string DroppedFindings { get; set; } = "";
    public long? GitHubReviewId { get; set; }
    public long? CheckRunId { get; set; }

    /// <summary>The review ended, but GitHub could not be told yet.</summary>
    public bool CheckPending { get; set; }

    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }

    /// <summary>Null when no price is configured for the model.</summary>
    public double? CostUsd { get; set; }

    /// <summary>How many times a worker has picked this up.</summary>
    public int Attempts { get; set; }

    /// <summary>Set while waiting to try again after a temporary failure.</summary>
    public DateTime? NextAttemptAt { get; set; }

    /// <summary>Model replies already paid for, as JSON keyed by request hash, so another attempt can pick up where this one stopped.</summary>
    public string? Checkpoint { get; set; }

    public DateTime QueuedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    /// <summary>Set once the summary and the text of the findings are gone. See <see cref="Retention"/>.</summary>
    public DateTime? TextRemovedAt { get; set; }

    public List<Finding> Findings { get; set; } = [];
}

/// <summary>What is known about a pull request apart from its reviews. Only there when it differs from the usual.</summary>
public class PullState
{
    public int Id { get; set; }
    public int RepositoryId { get; set; }
    public Repository Repository { get; set; } = null!;
    public int PrNumber { get; set; }

    /// <summary>Somebody asked for no more automatic reviews of it.</summary>
    public bool Paused { get; set; }
    public bool Closed { get; set; }

    /// <summary>Null when it was closed without merging.</summary>
    public DateTime? MergedAt { get; set; }
}

public class Finding
{
    public int Id { get; set; }
    public int ReviewId { get; set; }
    public Review Review { get; set; } = null!;
    public required string Path { get; set; }
    public int? StartLine { get; set; }
    public int? Line { get; set; }
    public Severity Severity { get; set; }
    public FindingCategory Category { get; set; }
    public required string Title { get; set; }
    public required string Body { get; set; }
    public string? Suggestion { get; set; }

    /// <summary>Set when the finding was posted as an inline comment.</summary>
    public long? GitHubCommentId { get; set; }

    public FindingState State { get; set; }
    public DateTime? StateChangedAt { get; set; }
    public string? FixedInSha { get; set; }
    public int ThumbsUp { get; set; }
    public int ThumbsDown { get; set; }
    public List<ThreadReply> Replies { get; set; } = [];
}

/// <summary>Somebody's reply to a finding on GitHub, for Gander to answer.</summary>
public class ThreadReply
{
    public int Id { get; set; }
    public int FindingId { get; set; }
    public Finding Finding { get; set; } = null!;
    public long GitHubCommentId { get; set; }
    public bool Done { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Something an admin or reviewer changed.</summary>
public class AuditEntry
{
    public int Id { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;

    /// <summary>The email they had then, which outlives the account.</summary>
    public required string Who { get; set; }
    public required string What { get; set; }
}

/// <summary>Two prompts or models run on the same pull requests.</summary>
public class Comparison
{
    public int Id { get; set; }
    public int RepositoryId { get; set; }
    public Repository Repository { get; set; } = null!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<Review> Reviews { get; set; } = [];
}
