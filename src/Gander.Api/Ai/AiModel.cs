using System.Text.Json;
using Gander.Api.Data;

namespace Gander.Api.Ai;

/// <param name="JsonSchema">The reply must be JSON matching this schema. Null asks for plain text.</param>
public record AiRequest(string Model, string System, string User, JsonElement? JsonSchema = null, string? Effort = null);

/// <param name="Model">The model that actually answered, which can differ from the one requested.</param>
public record AiReply(string Text, string Model, long InputTokens, long OutputTokens);

public record AiModelInfo(string Id, string Name, string Group);

/// <summary>A failure the user can act on, such as a bad key or an unknown model.</summary>
/// <param name="transient">The same request may work later, as with rate limits and outages.</param>
/// <param name="billed">What an answer that could not be used still cost.</param>
public class AiException(string message, Exception? inner = null, bool transient = false, AiReply? billed = null) : Exception(message, inner)
{
    public AiReply? Billed => billed;
    public bool Transient => transient;

    public static bool IsTransientStatus(int status) => status is 408 or 409 or 429 or >= 500;
}

public interface IAiClient
{
    Task<AiReply> CompleteAsync(AiRequest request, CancellationToken ct);
    Task<List<AiModelInfo>> ListModelsAsync(CancellationToken ct);
}

/// <summary>Decrypted connection details for one provider.</summary>
public record AiCredentials(
    ProviderKind Kind, string? Secret = null, string? SessionToken = null, string? AwsAccessKeyId = null,
    string? Region = null, string? BaseUrl = null);

public interface IAiClientFactory
{
    IAiClient Create(AiCredentials credentials);
}

public class AiClientFactory : IAiClientFactory
{
    /// <summary>Large reviews on a reasoning model can run for many minutes.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(20);

    public IAiClient Create(AiCredentials c) => c.Kind switch
    {
        ProviderKind.Anthropic => new AnthropicAiClient(c),
        ProviderKind.OpenAI => new OpenAiClient(c),
        ProviderKind.Bedrock => new BedrockAiClient(c),
        _ => throw new ArgumentOutOfRangeException(nameof(c)),
    };
}
