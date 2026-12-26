using Microsoft.Extensions.FileSystemGlobbing;

namespace Gander.Api.Reviews;

/// <summary>Skips generated files, plus whatever the repository's settings list.</summary>
public class IgnoreFilter
{
    private static readonly string[] Defaults =
    [
        "package-lock.json", "yarn.lock", "pnpm-lock.yaml", "bun.lock", "packages.lock.json", "Cargo.lock", "poetry.lock",
        "uv.lock", "Gemfile.lock", "composer.lock", "go.sum", "*.min.js", "*.min.css", "*.map", "*.snap", "*.svg",
        "node_modules/", "vendor/", "dist/",
    ];

    private readonly Matcher _matcher = new(StringComparison.Ordinal);

    public IgnoreFilter(string patterns)
    {
        var custom = patterns.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => !p.StartsWith('#'));
        foreach (var pattern in Defaults.Concat(custom)) _matcher.AddInclude(Expand(pattern));
    }

    public bool IsIgnored(string path) => _matcher.Match(path).HasMatches;

    /// <summary>Follows .gitignore: a pattern without a slash in the middle matches at any depth.</summary>
    private static string Expand(string pattern)
    {
        var anchored = pattern.TrimEnd('/').Contains('/');
        pattern = pattern.TrimStart('/');
        if (pattern.EndsWith('/')) pattern += "**";
        return anchored ? pattern : $"**/{pattern}";
    }
}
