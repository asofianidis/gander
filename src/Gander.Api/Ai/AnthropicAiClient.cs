using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Helpers;
using Anthropic.Models.Beta.Messages;

namespace Gander.Api.Ai;

public class AnthropicAiClient : IAiClient
{
    private const long PreferredMaxTokens = 64_000;

    // Models whose safety classifiers can decline a request, which happens on security-related code.
    // The API can then answer with a recommended fallback model in the same call.
    private static readonly string[] FallbackModels =
        ["claude-fable-5-2", "claude-fable-5-1", "claude-opus-5-6", "claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-6", "claude-sonnet-5-5"];

    private readonly AnthropicClient _client;
    private readonly bool _isFirstParty;

    public AnthropicAiClient(AiCredentials credentials)
    {
        _isFirstParty = credentials.BaseUrl is null;
        _client = new AnthropicClient
        {
            ApiKey = credentials.Secret,
            // Set explicitly so an ANTHROPIC_BASE_URL on the host cannot redirect the key.
            BaseUrl = credentials.BaseUrl ?? "https://api.anthropic.com",
            Timeout = AiClientFactory.Timeout,
        };
    }

    public Task<AiReply> CompleteAsync(AiRequest request, CancellationToken ct) => GuardAsync(async () =>
    {
        var parameters = new MessageCreateParams
        {
            Model = request.Model,
            MaxTokens = await MaxTokensAsync(request.Model, ct),
            System = request.System,
            Messages = [new BetaUserMessageParam { Content = request.User }],
        };
        if (request.JsonSchema is not null || request.Effort is not null)
        {
            parameters = parameters with
            {
                OutputConfig = new BetaOutputConfig
                {
                    Format = request.JsonSchema is { } schema
                        ? new BetaJsonOutputFormat { Schema = schema.EnumerateObject().ToDictionary(p => p.Name, p => p.Value) }
                        : null,
                    Effort = request.Effort is { } effort ? Enum.Parse<Effort>(effort, ignoreCase: true) : null,
                },
            };
        }

        if (_isFirstParty && FallbackModels.Contains(request.Model))
            parameters = parameters with { Betas = ["server-side-fallback-2026-07-01"], Fallbacks = new Default() };

        var message = await _client.Beta.Messages.CreateStreaming(parameters, ct).Aggregate();
        // An earlier text block can hold unfinished JSON, so read the last one.
        var text = message.Content.Select(b => b.Value).OfType<BetaTextBlock>().LastOrDefault()?.Text ?? "";
        var usage = message.Usage;
        var reply = new AiReply(text, message.Model.Raw(),
            usage.InputTokens + (usage.CacheReadInputTokens ?? 0) + (usage.CacheCreationInputTokens ?? 0), usage.OutputTokens);
        var stop = message.StopReason?.Raw();
        if (stop != "end_turn")
        {
            throw new AiException(stop switch
            {
                "refusal" => "The model declined to review this change.",
                "max_tokens" => "The model ran out of output tokens before finishing. Try a lower effort or a smaller pull request.",
                "schema_enforcement_failed" => "The model could not produce a valid review. Retry it.",
                _ => $"The model stopped early ({stop}).",
            }, billed: reply);
        }
        return reply;
    });

    public Task<List<AiModelInfo>> ListModelsAsync(CancellationToken ct) => GuardAsync(async () =>
    {
        var models = new List<AiModelInfo>();
        var page = await _client.Models.List(cancellationToken: ct);
        await foreach (var model in page.Paginate(ct)) models.Add(new AiModelInfo(model.ID, model.DisplayName, "Anthropic"));
        return models;
    });

    /// <summary>Older models reject a limit above their own, so ask the API what it is.</summary>
    private async Task<long> MaxTokensAsync(string model, CancellationToken ct)
    {
        try
        {
            var info = await _client.Models.Retrieve(model, cancellationToken: ct);
            return Math.Min(PreferredMaxTokens, info.MaxTokens is > 0 and { } max ? max : PreferredMaxTokens);
        }
        catch (AnthropicNotFoundException)
        {
            // Gateways often proxy only the Messages endpoint. A bad model name fails on the real call.
            return PreferredMaxTokens;
        }
    }

    private static async Task<T> GuardAsync<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (AnthropicUnauthorizedException e) { throw new AiException("Anthropic rejected the API key.", e); }
        catch (AnthropicNotFoundException e) { throw new AiException("Anthropic does not recognize that model.", e); }
        catch (AnthropicRateLimitException e) { throw new AiException("Anthropic rate limit reached. Retry in a few minutes.", e, transient: true); }
        catch (AnthropicApiException e) { throw new AiException($"Anthropic returned an error: {e.Message}", e, AiException.IsTransientStatus((int)e.StatusCode)); }
        catch (Exception e) when (e is AnthropicIOException or AnthropicSseException)
        {
            throw new AiException($"The connection to Anthropic failed: {e.Message}", e, transient: true);
        }
        catch (AnthropicException e) { throw new AiException($"Could not get a reply from Anthropic: {e.Message}", e); }
    }
}
