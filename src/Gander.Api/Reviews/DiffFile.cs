using System.Text;
using System.Text.RegularExpressions;

namespace Gander.Api.Reviews;

/// <summary>One changed file, parsed so the model sees line numbers and we know which lines accept comments.</summary>
public partial class DiffFile
{
    // Line number in the new version of the file -> index of the hunk it belongs to.
    private readonly Dictionary<int, int> _lines = [];

    public string Path { get; }

    /// <summary>The diff as GitHub sent it.</summary>
    public string Patch { get; }

    /// <summary>The diff with new-file line numbers in the margin.</summary>
    public string Annotated { get; }

    public DiffFile(string path, string patch)
    {
        (Path, Patch) = (path, patch);
        var text = new StringBuilder();
        int line = 0, hunk = -1;
        foreach (var raw in patch.Split('\n'))
        {
            var header = HunkHeader().Match(raw);
            if (header.Success)
            {
                line = int.Parse(header.Groups[1].Value);
                hunk++;
                text.Append(raw).Append('\n');
            }
            else if (raw.StartsWith('-'))
            {
                text.Append("      ").Append(raw).Append('\n');
            }
            else if (!raw.StartsWith('\\') && hunk >= 0) // "\ No newline at end of file" is not a line.
            {
                _lines[line] = hunk;
                text.Append($"{line,5} ").Append(raw).Append('\n');
                line++;
            }
        }
        Annotated = text.ToString();
    }

    /// <summary>GitHub only accepts comments on lines in the diff, and ranges must stay inside one hunk.</summary>
    public bool CanComment(int? start, int? end) =>
        end is { } e && _lines.TryGetValue(e, out var hunk)
        && (start is not { } s || (s <= e && _lines.TryGetValue(s, out var startHunk) && startHunk == hunk));

    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@")]
    private static partial Regex HunkHeader();
}
