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
        var text = new StringBuilder($"**{f.Severity} · {f.Category}: {Clean(f.Title)}**\n\n{Clean(f.Body)}\n");
        if (f.Suggestion is not null)
        {
            // The fence must be longer than any run of backticks inside it.
            var longest = Backticks().Matches(f.Suggestion).Select(m => m.Length).DefaultIfEmpty(0).Max();
            var fence = new string('`', Math.Max(3, longest + 1));
            text.Append($"\n{fence}suggestion\n{f.Suggestion.TrimEnd('\n')}\n{fence}\n");
        }
        return text.Append('\n').Append(Marker(f)).ToString();
    }

    public static string Summary(Review review, IReadOnlyCollection<Finding> all, IReadOnlyCollection<Finding> notInline, int omitted)
    {
        var text = new StringBuilder($"### Gander review\n\n{Clean(review.Summary ?? "")}\n\n");
        if (review.Risk is not null) text.Append($"**Risk:** {review.Risk} · ");
        var counts = all.GroupBy(f => f.Severity).OrderByDescending(g => g.Key).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}");
        text.Append($"**Findings:** {(all.Count == 0 ? "none" : string.Join(", ", counts))}\n");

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
        if (omitted > 0) notes.Add($"{Count(omitted, "less severe finding")} left out.");
        return text.Append($"\n<sub>{string.Join(' ', notes)}</sub>\n{Marker(review)}").ToString();
    }

    /// <summary>
    /// Stops model output from pinging people or hiding text in HTML comments. Code is left alone, because
    /// GitHub does not process it and an at sign there is usually a decorator.
    /// </summary>
    public static string Clean(string markdown) => CodeOrSpecial().Replace(markdown, m => m.Value switch
    {
        "@" => "@\u200b",
        "<!--" => "&lt;!--",
        _ => m.Value,
    });

    public static string ShortSha(Review review) => Short(review.HeadSha);

    private static string Short(string sha) => sha[..Math.Min(7, sha.Length)];

    private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    [GeneratedRegex(@"```.*?(?:```|\z)|`[^`\n]*`|(?<!\w)@(?=\w)|<!--", RegexOptions.Singleline)]
    private static partial Regex CodeOrSpecial();

    [GeneratedRegex("`+")]
    private static partial Regex Backticks();
}
