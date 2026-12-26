using System.Text;
using System.Text.RegularExpressions;
using Gander.Api.Data;

namespace Gander.Api.Reviews;

/// <summary>Formats findings as GitHub Markdown.</summary>
public static partial class ReviewComment
{
    public static string Marker(Finding finding) => $"<!-- gander:finding:{finding.Id} -->";

    public static string Marker(Review review) => $"<!-- gander:review:{review.Id} -->";

    public static string Inline(Finding f)
    {
        var text = new StringBuilder();
        if (f.State == FindingState.Fixed) text.Append($"> ✅ **Fixed{(f.FixedInSha is null ? "" : $" in {Short(f.FixedInSha)}")}**\n\n");
        if (f.State == FindingState.Dismissed) text.Append("> **Dismissed**\n\n");
        text.Append($"**{f.Severity} · {f.Category}: {Clean(f.Title)}**\n\n{Clean(f.Body)}\n");
        if (f.Suggestion is not null && f.State == FindingState.Open)
        {
            // The fence must be longer than any run of backticks inside it.
            var longest = Backticks().Matches(f.Suggestion).Select(m => m.Length).DefaultIfEmpty(0).Max();
            var fence = new string('`', Math.Max(3, longest + 1));
            text.Append($"\n{fence}suggestion\n{f.Suggestion.TrimEnd('\n')}\n{fence}\n");
        }
        return text.Append('\n').Append(Marker(f)).ToString();
    }

    /// <param name="earlier">Findings from earlier reviews that are still open.</param>
    public static string Summary(Review review, IReadOnlyCollection<Finding> all, IReadOnlyCollection<Finding> notInline, int omitted,
        IReadOnlyCollection<Finding> earlier, int fixedCount)
    {
        var text = new StringBuilder($"### Gander review\n\n{Clean(review.Summary ?? "")}\n\n");
        if (review.Risk is not null) text.Append($"**Risk:** {review.Risk} · ");
        text.Append($"**{(earlier.Count > 0 ? "New findings" : "Findings")}:** {Counts(all)}");
        if (fixedCount > 0) text.Append($" · **Fixed:** {fixedCount}");
        text.Append('\n');

        if (earlier.Count > 0)
        {
            const int shown = 10;
            text.Append($"\n**Still open from earlier reviews:** {Counts(earlier)}\n");
            foreach (var f in earlier.OrderByDescending(f => f.Severity).Take(shown))
            {
                var title = Clean(f.Title).Replace("[", "\\[").Replace("]", "\\]");
                text.Append($"- {f.Severity}: {(f.GitHubCommentId is { } id ? $"[{title}]({review.PrUrl}#discussion_r{id})" : title)} (`{f.Path}`)\n");
            }
            if (earlier.Count > shown) text.Append($"- and {earlier.Count - shown} more\n");
        }

        var missed = SkippedFile.Parse(review.SkippedFiles).Where(f => f.Missed).ToList();
        if (missed.Count > 0)
        {
            const int shown = 10;
            text.Append($"\n**Not reviewed:** {Count(missed.Count, "file")}\n");
            foreach (var f in missed.Take(shown)) text.Append($"- `{f.Path.Replace('`', '\'')}` ({f.Explanation})\n");
            if (missed.Count > shown) text.Append($"- and {missed.Count - shown} more\n");
        }

        if (notInline.Count > 0)
        {
            text.Append("\n#### Outside the changed lines\n");
            foreach (var f in notInline)
                text.Append($"\n**{f.Severity} · {f.Category}: {Clean(f.Title)}** (`{f.Path}{(f.Line is { } l ? $":{l}" : "")}`)\n\n{Clean(f.Body)}\n");
        }

        var notes = new List<string> { $"Reviewed {Count(review.FilesReviewed, "file")}{(review.SinceSha is null ? "" : $" changed since {Short(review.SinceSha)}")} at {ShortSha(review)} with {review.Model}." };
        var ignored = review.FilesSkipped - missed.Count;
        if (ignored > 0) notes.Add($"{Count(ignored, "file")} skipped (ignored or binary).");
        if (review.Warning is not null) notes.Add(Clean(review.Warning));
        if (review.DroppedFindings.Length > 0) notes.Add($"{Count(review.DroppedFindings.Split('\n').Length, "finding")} left out after a second look.");
        if (omitted > 0) notes.Add($"{Count(omitted, "less severe finding")} left out.");
        return text.Append($"\n<sub>{string.Join(' ', notes)}</sub>\n{Marker(review)}").ToString();
    }

    /// <summary>
    /// Stops model output from pinging people, hiding text in HTML, or loading images from other servers, which could
    /// carry code along in their address. Code is left alone, because GitHub does not process it and an at sign there
    /// is usually a decorator.
    /// </summary>
    public static string Clean(string markdown) => CodeOrSpecial().Replace(markdown, m => m.Value switch
    {
        "@" => "@\u200b",
        "<" => "&lt;",
        "![" => "!\\[",
        // GitHub may see code where this does not, or the other way round, so anything there that could load an image is broken up too.
        _ => RemoteImage().Replace(m.Value, i => i.Value.Insert(1, "\u200b")),
    });

    public static string ShortSha(Review review) => Short(review.HeadSha);

    private static string Short(string sha) => sha[..Math.Min(7, sha.Length)];

    private static string Counts(IReadOnlyCollection<Finding> findings) => findings.Count == 0 ? "none" : string.Join(", ",
        findings.GroupBy(f => f.Severity).OrderByDescending(g => g.Key).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}"));

    private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    [GeneratedRegex(@"```.*?(?:```|\z)|`[^`\n]*`|(?<!\w)@(?=\w)|<(?=[a-zA-Z/!?])|!\[", RegexOptions.Singleline)]
    private static partial Regex CodeOrSpecial();

    [GeneratedRegex(@"!\[(?=.*//)|<(?=(?:img|image|picture|source|video|audio|svg|iframe|input)\b.*//)", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex RemoteImage();

    [GeneratedRegex("`+")]
    private static partial Regex Backticks();
}
