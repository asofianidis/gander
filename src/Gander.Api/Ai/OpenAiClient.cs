using System.ClientModel;
using System.Text.RegularExpressions;
using OpenAI;
using OpenAI.Chat;

namespace Gander.Api.Ai;

/// <summary>OpenAI, or any server that speaks its chat completions API.</summary>
public partial class OpenAiClient : IAiClient
{
    private readonly OpenAIClient _client;
    private readonly bool _isFirstParty;

    public OpenAiClient(AiCredentials credentials)
    {
        _isFirstParty = credentials.BaseUrl is null;
        var options = new OpenAIClientOptions { NetworkTimeout = AiClientFactory.Timeout };
        if (credentials.BaseUrl is { } url) options.Endpoint = new Uri(url);
        // Local servers often need no key, but the SDK insists on a value.
        _client = new OpenAIClient(new ApiKeyCredential(string.IsNullOrEmpty(credentials.Secret) ? "none" : credentials.Secret), options);
    }

    public Task<AiReply> CompleteAsync(AiRequest request, CancellationToken ct) => GuardAsync(async () =>
    {
        var options = new ChatCompletionOptions();
        if (request.JsonSchema is { } schema)
            options.ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat("review", BinaryData.FromString(schema.GetRawText()), jsonSchemaIsStrict: true);
#pragma warning disable OPENAI001 // Reasoning effort is still marked experimental in the SDK.
        if (request.Effort is { } effort) options.ReasoningEffortLevel = new ChatReasoningEffortLevel(effort);
#pragma warning restore OPENAI001

        ChatCompletion completion = await _client.GetChatClient(request.Model).CompleteChatAsync(
            [new SystemChatMessage(request.System), new UserChatMessage(request.User)], options, ct);

        var reply = new AiReply(string.Concat(completion.Content.Select(c => c.Text)), completion.Model ?? request.Model,
            completion.Usage?.InputTokenCount ?? 0, completion.Usage?.OutputTokenCount ?? 0);
        if (!string.IsNullOrEmpty(completion.Refusal) || completion.FinishReason == ChatFinishReason.ContentFilter)
            throw new AiException("The model declined to review this change.", billed: reply);
        if (completion.FinishReason == ChatFinishReason.Length)
            throw new AiException("The model ran out of output tokens before finishing. Try a lower effort or a smaller pull request.", billed: reply);
        return reply;
    });

    public Task<List<AiModelInfo>> ListModelsAsync(CancellationToken ct) => GuardAsync(async () =>
    {
        var models = (await _client.GetOpenAIModelClient().GetModelsAsync(ct)).Value;
        return models
            // OpenAI's list mixes in speech, image and embedding models and does not label them.
            .Where(m => !_isFirstParty || !NotChat().IsMatch(m.Id))
            .OrderByDescending(m => m.CreatedAt)
            .Select(m => new AiModelInfo(m.Id, m.Id, _isFirstParty ? "OpenAI" : "Models"))
            .ToList();
    });

    [GeneratedRegex("embedding|whisper|tts|dall-e|image|audio|realtime|transcribe|moderation|sora|babbage|davinci|instruct", RegexOptions.IgnoreCase)]
    private static partial Regex NotChat();

    private static async Task<T> GuardAsync<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (ClientResultException e)
        {
            throw new AiException(e.Status switch
            {
                401 => "OpenAI rejected the API key.",
                404 => "OpenAI does not recognize that model.",
                429 => "OpenAI rate limit or quota reached.",
                _ => $"OpenAI returned an error: {e.Message}",
            }, e, AiException.IsTransientStatus(e.Status));
        }
        catch (Exception e) when (e is HttpRequestException or AggregateException or UriFormatException)
        {
            throw new AiException($"Could not reach the OpenAI endpoint: {e.Message}", e, transient: e is not UriFormatException);
        }
    }
}
