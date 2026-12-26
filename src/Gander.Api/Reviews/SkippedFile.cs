namespace Gander.Api.Reviews;

public enum SkipReason
{
    /// <summary>Matches an ignore pattern.</summary>
    Ignored,
    /// <summary>Binary, or renamed without changes.</summary>
    NoText,
    TooLarge,
    /// <summary>The pull request has more changes than one review covers.</summary>
    OverLimit,
    /// <summary>The model could not review the part this file was in.</summary>
    Failed,
    /// <summary>The monthly budget ran out partway through.</summary>
    Budget,
}

public record SkippedFile(SkipReason Reason, string Path)
{
    /// <summary>True when somebody would expect this file to have been reviewed.</summary>
    public bool Missed => Reason is not (SkipReason.Ignored or SkipReason.NoText);

    /// <summary>True when the next review should pick this file up even if it has not changed.</summary>
    public bool Pending => Reason is SkipReason.OverLimit or SkipReason.Failed or SkipReason.Budget;

    public string Explanation => Reason switch
    {
        SkipReason.TooLarge => "too large",
        SkipReason.OverLimit => "over the size limit for one review",
        SkipReason.Failed => "the model did not answer",
        SkipReason.Budget => "the monthly budget ran out",
        SkipReason.NoText => "no text changes",
        _ => "ignored",
    };

    public static string Serialize(IEnumerable<SkippedFile> files) => string.Join('\n', files.Select(f => $"{f.Reason}\t{f.Path}"));

    public static List<SkippedFile> Parse(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Split('\t', 2)).Select(p => new SkippedFile(Enum.Parse<SkipReason>(p[0]), p[1])).ToList();
}
