using Gander.Api.Ai;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Reviews;

/// <summary>Finds the model a repository uses, and what its replies cost.</summary>
public class ModelChoice(GanderDb db, IAiClientFactory ai, SecretProtector secrets)
{
    public async Task<(IAiClient Client, AiProvider Provider, string Model)> ForAsync(int? providerId, string? model, CancellationToken ct)
    {
        var provider = await db.Providers.SingleOrDefaultAsync(p => providerId == null ? p.IsDefault : p.Id == providerId, ct)
            ?? throw new UserFacingException("Add an AI provider before running reviews.");
        // A model only makes sense for the provider it was picked from.
        return (ai.Create(ProviderEndpoints.Credentials(provider, secrets)), provider, (providerId is null ? null : model) ?? provider.DefaultModel);
    }

    /// <summary>The backup for a provider that failed, or null if it has none.</summary>
    public async Task<(IAiClient Client, AiProvider Provider, string Model)?> FallbackAsync(AiProvider failed, CancellationToken ct) =>
        failed.FallbackProviderId is { } id ? await ForAsync(id, null, ct) : null;

    /// <returns>The model that answered, and the cost in dollars or null when it has no price.</returns>
    public async Task<(string Model, double? Cost)> PriceAsync(string requested, AiReply reply, CancellationToken ct)
    {
        // Providers often append a snapshot date. Anything else means another model answered.
        var answeredBy = reply.Model.StartsWith(requested) ? requested : reply.Model;
        var price = await db.ModelPrices.AsNoTracking().SingleOrDefaultAsync(p => p.Model == answeredBy, ct);
        return (answeredBy, price is null ? null : (reply.InputTokens * price.InputPerMillion + reply.OutputTokens * price.OutputPerMillion) / 1e6);
    }
}
