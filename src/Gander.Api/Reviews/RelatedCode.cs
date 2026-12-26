using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Gander.Api.Reviews;

/// <summary>
/// Finds code outside the pull request that uses what it changes, so the model can spot broken callers. Works on
/// names alone, which makes it approximate but the same for every language.
/// </summary>
public static class RelatedCode
{
    private const int MaxSymbols = 40;
    private const int MaxFileBytes = 500_000;
    private const long MaxTotalBytes = 500_000_000;
    private const int ContextLines = 2;
    /// <summary>A name used in more files than this is too general to say anything.</summary>
    private const int MaxFilesPerSymbol = 25;
    private const int UsesPerSymbol = 5;

    public record Use(string Symbol, string Path, int Line, string Snippet);

    // These run on untrusted code, so they use the engine that cannot be made to backtrack.
    private static readonly Regex[] Definitions =
    [
        new(@"\b(?:class|interface|struct|enum|record|trait|protocol|def|func|fun|function|fn|type|module)\s+(?:\([^)]*\)\s*)?([A-Za-z_]\w{3,})", RegexOptions.NonBacktracking),
        new(@"\bexport\s+(?:const|let|var)\s+([A-Za-z_]\w{3,})", RegexOptions.NonBacktracking),
        new(@"\b(?:public|private|protected|internal|static|virtual|override|abstract|async|final)\s[\w<>\[\],.?\s]*?([A-Za-z_]\w{3,})\s*(?:<[^>()]*>)?\s*\(", RegexOptions.NonBacktracking),
        new(@"\b(?:public|internal|protected)\s[\w<>\[\],.?\s]*?([A-Za-z_]\w{3,})\s*(?:\{|=>)", RegexOptions.NonBacktracking),
    ];

    private static readonly HashSet<string> NotNames =
        ["this", "base", "void", "string", "bool", "else", "return", "where", "while", "switch", "using", "with", "from", "main", "Main", "test", "init", "self", "super", "constructor", "ToString", "Equals", "GetHashCode"];

    /// <summary>Names defined on changed lines, or around them according to the hunk header.</summary>
    public static List<string> Symbols(string patch)
    {
        var changed = new List<string>();
        var around = new List<string>();
        foreach (var line in patch.Split('\n'))
        {
            if (line.Length is 0 or > 1000) continue;
            if (line[0] is '+' or '-') Collect(line[1..], changed);
            else if (line.StartsWith("@@") && line.IndexOf("@@", 2, StringComparison.Ordinal) is > 0 and var end) Collect(line[(end + 2)..], around);
        }
        return changed.Concat(around).Distinct().ToList();

        static void Collect(string line, List<string> into) => into.AddRange(
            Definitions.SelectMany(d => d.Matches(line)).Select(m => m.Groups[1].Value).Where(name => !NotNames.Contains(name)));
    }

    /// <summary>Searches a repository archive as it downloads, without writing it to disk.</summary>
    /// <param name="exclude">Files to leave out, such as the ones already in the pull request.</param>
    public static async Task<List<Use>> SearchAsync(Stream tarball, IReadOnlyCollection<string> symbols, Func<string, bool> exclude, CancellationToken ct)
    {
        var wanted = symbols.Take(MaxSymbols).ToList();
        if (wanted.Count == 0) return [];
        var pattern = new Regex($@"\b(?:{string.Join('|', wanted.Select(Regex.Escape))})\b", RegexOptions.NonBacktracking);
        var uses = wanted.ToDictionary(s => s, _ => new List<Use>());
        var fileCounts = wanted.ToDictionary(s => s, _ => 0);
        long total = 0;

        await using var gzip = new GZipStream(tarball, CompressionMode.Decompress);
        await using var tar = new TarReader(gzip);
        while (await tar.GetNextEntryAsync(cancellationToken: ct) is { } entry)
        {
            total += entry.Length;
            if (total > MaxTotalBytes) break;
            // Everything is inside one folder named after the commit.
            var path = entry.Name[(entry.Name.IndexOf('/') + 1)..];
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null
                || entry.Length is 0 or > MaxFileBytes || exclude(path)) continue;

            var bytes = new byte[entry.Length];
            await entry.DataStream.ReadExactlyAsync(bytes, ct);
            if (bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).Contains((byte)0)) continue; // Binary.
            var text = Encoding.UTF8.GetString(bytes);
            if (!pattern.IsMatch(text)) continue;

            var lines = text.Split('\n');
            var seen = new HashSet<string>();
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length > 1000) continue; // Generated or minified.
                foreach (Match match in pattern.Matches(lines[i]))
                {
                    // One use per file keeps the examples varied.
                    if (!seen.Add(match.Value)) continue;
                    fileCounts[match.Value]++;
                    if (uses[match.Value].Count >= UsesPerSymbol) continue;
                    var (from, to) = (Math.Max(0, i - ContextLines), Math.Min(lines.Length - 1, i + ContextLines));
                    var snippet = string.Join('\n', Enumerable.Range(from, to - from + 1).Select(n => $"{n + 1,5} {(lines[n].Length > 200 ? lines[n][..200] : lines[n]).TrimEnd('\r')}"));
                    uses[match.Value].Add(new Use(match.Value, path, i + 1, snippet));
                }
            }
        }
        return wanted.Where(s => fileCounts[s] <= MaxFilesPerSymbol).SelectMany(s => uses[s]).ToList();
    }
}
