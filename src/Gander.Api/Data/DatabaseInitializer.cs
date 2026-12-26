using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Data;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GanderDb>();
        await db.Database.MigrateAsync();
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

        // The settings row doubles as the marker for first start, so seeded rows a user deletes stay deleted.
        if (await db.Settings.AnyAsync()) return;

        db.Settings.Add(new InstanceSettings());
        db.Prompts.Add(new Prompt
        {
            Name = "General review",
            Description = "Balanced review focused on defects that matter.",
            IsDefault = true,
            Versions = [new PromptVersion { Version = 1, Content = DefaultPrompt }],
        });
        db.ModelPrices.AddRange(AnthropicPrices.Select(p =>
            new ModelPrice { Model = p.Model, InputPerMillion = p.Input, OutputPerMillion = p.Output }));
        await db.SaveChangesAsync();
    }

    // Anthropic first-party list prices as of December 2026. Editable in settings.
    private static readonly (string Model, double Input, double Output)[] AnthropicPrices =
    [
        ("claude-fable-5-2", 8, 40),
        ("claude-opus-5-6", 4, 20),
        ("claude-opus-5-5", 4, 20),
        ("claude-sonnet-5-6", 2, 10),
        ("claude-sonnet-5-5", 2, 10),
        ("claude-haiku-5-5", 0.10, 0.50),
    ];

    public const string DefaultPrompt =
        """
        You are a senior engineer reviewing a pull request for a teammate.

        Look for problems that would matter in production:
        - Logic errors, unhandled edge cases and broken error handling
        - Security issues such as injection, missing authorization and leaked secrets
        - Race conditions, resource leaks and data loss
        - Performance problems that will show up at realistic scale
        - Changed behavior that callers or tests do not account for

        Report a problem only when you can describe how it goes wrong. Skip formatting, naming
        preferences and anything a linter would catch. A clean pull request with no findings is a
        good outcome, so do not invent issues to fill space.

        Be direct and kind. Explain the impact first, then the fix.
        """;
}
