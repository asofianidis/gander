using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Gander.Api.Data;

public class GanderDb(DbContextOptions<GanderDb> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<InstanceSettings> Settings => Set<InstanceSettings>();
    public DbSet<GitHubApp> GitHubApps => Set<GitHubApp>();
    public DbSet<Installation> Installations => Set<Installation>();
    public DbSet<Repository> Repositories => Set<Repository>();
    public DbSet<Prompt> Prompts => Set<Prompt>();
    public DbSet<PromptVersion> PromptVersions => Set<PromptVersion>();
    public DbSet<AiProvider> Providers => Set<AiProvider>();
    public DbSet<ModelPrice> ModelPrices => Set<ModelPrice>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<PullState> PullStates => Set<PullState>();
    public DbSet<Comparison> Comparisons => Set<Comparison>();
    public DbSet<Finding> Findings => Set<Finding>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<ThreadReply> ThreadReplies => Set<ThreadReply>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // SQLite has no date type, so values come back with an unspecified kind unless we restore it.
        builder.Properties<DateTime>().HaveConversion<UtcConverter>();
        builder.Properties<UserRole>().HaveConversion<string>();
        builder.Properties<ProviderKind>().HaveConversion<string>();
        builder.Properties<ReviewTrigger>().HaveConversion<string>();
        builder.Properties<ReviewStatus>().HaveConversion<string>();
        builder.Properties<FindingState>().HaveConversion<string>();
        builder.Properties<AlertService>().HaveConversion<string>();
        builder.Properties<Variant>().HaveConversion<string>();
        builder.Properties<RiskLevel>().HaveConversion<string>();
        builder.Properties<FindingCategory>().HaveConversion<string>();
        // Severity stays an integer because it is ordered.
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<User>(e =>
        {
            e.HasIndex(u => u.Email).IsUnique();
            // The sentinel lets a false value be saved in spite of the default, which is for accounts that already exist.
            e.Property(u => u.AllRepositories).HasDefaultValue(true).HasSentinel(true);
            e.HasMany(u => u.Repositories).WithMany().UsingEntity("UserRepositories");
        });
        model.Entity<InstanceSettings>(e =>
        {
            e.Property(s => s.AlertOnCritical).HasDefaultValue(true).HasSentinel(true);
            e.Property(s => s.AlertOnFailure).HasDefaultValue(true).HasSentinel(true);
            e.Property(s => s.AlertOnBudget).HasDefaultValue(true).HasSentinel(true);
        });
        model.Entity<GitHubApp>().HasIndex(a => a.AppId).IsUnique();
        model.Entity<Installation>().HasIndex(i => i.GitHubId).IsUnique();
        model.Entity<ModelPrice>().HasIndex(p => p.Model).IsUnique();
        model.Entity<PromptVersion>().HasIndex(v => new { v.PromptId, v.Version }).IsUnique();

        model.Entity<Repository>(e =>
        {
            e.HasIndex(r => r.GitHubId).IsUnique();
            e.Property(r => r.IncludeGuidelines).HasDefaultValue(true).HasSentinel(true);
            e.Property(r => r.LearnFromFeedback).HasDefaultValue(true).HasSentinel(true);
            e.Property(r => r.ReplyToComments).HasDefaultValue(true).HasSentinel(true);
            e.Property(r => r.IncludeRelatedCode).HasDefaultValue(true).HasSentinel(true);
            e.HasOne(r => r.Installation).WithMany(i => i.Repositories).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(r => r.Prompt).WithMany().OnDelete(DeleteBehavior.SetNull);
            e.HasOne(r => r.Provider).WithMany().OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<PullState>().HasIndex(p => new { p.RepositoryId, p.PrNumber }).IsUnique();

        // GitHub can deliver the same comment twice.
        model.Entity<ThreadReply>().HasIndex(r => r.GitHubCommentId).IsUnique();
        model.Entity<Finding>().HasIndex(f => f.GitHubCommentId);
        model.Entity<Finding>().Property(f => f.State).HasDefaultValue(FindingState.Open);

        model.Entity<Review>(e =>
        {
            e.HasIndex(r => new { r.RepositoryId, r.PrNumber });
            e.HasIndex(r => r.Status);
            e.HasIndex(r => r.QueuedAt);
            e.HasOne(r => r.Prompt).WithMany().OnDelete(DeleteBehavior.SetNull);
            e.HasOne(r => r.Provider).WithMany().OnDelete(DeleteBehavior.SetNull);
        });
    }

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}
