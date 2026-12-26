using Gander.Api.Data;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Gander.Api.Reviews;

/// <summary>Settings a repository keeps next to its code, in <see cref="FileName"/>.</summary>
public class RepositoryConfig
{
    public const string FileName = ".gander.yml";

    /// <summary>Added to the prompt.</summary>
    public string? Instructions { get; set; }
    /// <summary>Paths of files, such as a style guide, to add to the prompt.</summary>
    public List<string>? Guidelines { get; set; }
    /// <summary>Added to the ignored paths in the app.</summary>
    public List<string>? Ignore { get; set; }
    public Severity? MinSeverity { get; set; }
    public int? MaxComments { get; set; }
    /// <summary>Extra instructions for some paths.</summary>
    public List<PathRule>? Paths { get; set; }

    public class PathRule
    {
        public string Path { get; set; } = "";
        public string Instructions { get; set; } = "";
    }

    /// <exception cref="FormatException">The file is not valid. The message says why.</exception>
    public static RepositoryConfig Parse(string yaml)
    {
        if (yaml.Length > 50_000) throw new FormatException("It is longer than 50,000 characters.");
        RepositoryConfig config;
        try
        {
            config = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance)
                .WithEnumNamingConvention(LowerCaseNamingConvention.Instance).Build().Deserialize<RepositoryConfig?>(yaml) ?? new();
        }
        catch (YamlException e)
        {
            throw new FormatException($"Line {e.Start.Line}: {e.InnerException?.Message ?? e.Message}", e);
        }
        if (config.MaxComments is < 1 or > 100) throw new FormatException("max_comments must be between 1 and 100.");
        if (config.Paths?.Any(p => p is null || string.IsNullOrWhiteSpace(p.Path) || string.IsNullOrWhiteSpace(p.Instructions)) == true)
            throw new FormatException("Each entry under paths needs a path and instructions.");
        return config;
    }
}
