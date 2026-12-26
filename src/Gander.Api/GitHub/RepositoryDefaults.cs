using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Gander.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.GitHub;

/// <summary>The settings repositories start out with.</summary>
public static class RepositoryDefaults
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public static async Task<RepositorySettings> GetAsync(GanderDb db, CancellationToken ct)
    {
        var settings = JsonSerializer.SerializeToNode(RepositorySettings.From(new Repository { FullName = "" }), Json)!.AsObject();
        // Laid over the built-in values, so a setting added in a later version gets its proper default.
        if (await db.Settings.Select(s => s.RepositoryDefaults).SingleAsync(ct) is { } saved)
            foreach (var (name, value) in JsonNode.Parse(saved)!.AsObject()) settings[name] = value?.DeepClone();
        var result = settings.Deserialize<RepositorySettings>(Json)!;

        // They may have been deleted since.
        if (result.PromptId is { } prompt && !await db.Prompts.AnyAsync(p => p.Id == prompt, ct)) result = result with { PromptId = null };
        if (result.ProviderId is { } provider && !await db.Providers.AnyAsync(p => p.Id == provider, ct)) result = result with { ProviderId = null, Model = null };
        return result;
    }

    public static Task SaveAsync(GanderDb db, RepositorySettings settings)
    {
        var json = JsonSerializer.Serialize(settings, Json);
        return db.Settings.ExecuteUpdateAsync(s => s.SetProperty(x => x.RepositoryDefaults, json));
    }
}
