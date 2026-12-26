using Amazon;
using Amazon.Bedrock;
using Amazon.Bedrock.Model;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime;

namespace Gander.Api.Ai;

/// <summary>Uses the Converse API, which works the same way across every vendor's models.</summary>
public class BedrockAiClient(AiCredentials credentials) : IAiClient
{
    private readonly RegionEndpoint _region = RegionEndpoint.GetBySystemName(
        credentials.Region ?? throw new AiException("Choose an AWS region."));

    public Task<AiReply> CompleteAsync(AiRequest request, CancellationToken ct) => GuardAsync(async () =>
    {
        var config = new AmazonBedrockRuntimeConfig { RegionEndpoint = _region, Timeout = AiClientFactory.Timeout };
        using var client = Credentials() is { } c ? new AmazonBedrockRuntimeClient(c, config) : new AmazonBedrockRuntimeClient(config);

        // No token limit is set, so each model uses its own maximum.
        var converse = new ConverseRequest
        {
            ModelId = request.Model,
            System = [new SystemContentBlock { Text = request.System }],
            Messages = [new Message { Role = ConversationRole.User, Content = [new ContentBlock { Text = request.User }] }],
        };
        if (request.JsonSchema is not null || request.Effort is not null)
        {
            converse.OutputConfig = new OutputConfig { Effort = request.Effort };
            if (request.JsonSchema is { } schema)
            {
                converse.OutputConfig.TextFormat = new OutputFormat
                {
                    Type = OutputFormatType.Json_schema,
                    Structure = new OutputFormatStructure { JsonSchema = new JsonSchemaDefinition { Name = "review", Schema = schema.GetRawText() } },
                };
            }
        }

        ConverseResponse response;
        try
        {
            response = await client.ConverseAsync(converse, ct);
        }
        catch (Amazon.BedrockRuntime.Model.ValidationException) when (converse.OutputConfig is not null)
        {
            // Many catalog models support neither option. The prompt also describes the format, so go on without them.
            converse.OutputConfig = null;
            response = await client.ConverseAsync(converse, ct);
        }

        // Reasoning arrives as separate blocks without text.
        var text = string.Concat((response.Output?.Message?.Content ?? []).Select(b => b.Text));
        var reply = new AiReply(text, request.Model, response.Usage?.InputTokens ?? 0, response.Usage?.OutputTokens ?? 0);
        if (response.StopReason == StopReason.Max_tokens)
            throw new AiException("The model ran out of output tokens before finishing. Try a model with a larger output limit.", billed: reply);
        if (response.StopReason != StopReason.End_turn && response.StopReason != StopReason.Stop_sequence)
            throw new AiException($"The model stopped early ({response.StopReason}).", billed: reply);
        return reply;
    });

    /// <summary>
    /// Lists the catalog's text models. Newer models can only be called through an inference profile, which
    /// routes across regions, so those are listed alongside the models that can be called directly.
    /// </summary>
    public Task<List<AiModelInfo>> ListModelsAsync(CancellationToken ct) => GuardAsync(async () =>
    {
        using var client = Credentials() is { } c ? new AmazonBedrockClient(c, _region) : new AmazonBedrockClient(_region);
        var catalog = (await client.ListFoundationModelsAsync(
                new ListFoundationModelsRequest { ByOutputModality = Amazon.Bedrock.ModelModality.TEXT }, ct)).ModelSummaries ?? [];
        var byId = catalog.DistinctBy(m => m.ModelId).ToDictionary(m => m.ModelId);

        var models = catalog
            .Where(m => m.ModelLifecycle?.Status == FoundationModelLifecycleStatus.ACTIVE
                        && m.InferenceTypesSupported?.Contains(Amazon.Bedrock.InferenceType.ON_DEMAND) == true)
            .Select(m => new AiModelInfo(m.ModelId, m.ModelName, m.ProviderName))
            .ToList();

        string? next = null;
        do
        {
            ListInferenceProfilesResponse page;
            try
            {
                page = await client.ListInferenceProfilesAsync(new ListInferenceProfilesRequest { MaxResults = 100, NextToken = next }, ct);
            }
            catch (Amazon.Bedrock.Model.AccessDeniedException) when (models.Count > 0)
            {
                break; // The policy allows the catalog but not profiles. Show what we can.
            }

            foreach (var profile in page.InferenceProfileSummaries ?? [])
            {
                var underlying = profile.Models?.Select(m => m.ModelArn?.Split('/')[^1]).FirstOrDefault(id => id is not null && byId.ContainsKey(id));
                if (underlying is not null)
                    models.Add(new AiModelInfo(profile.InferenceProfileId, profile.InferenceProfileName, byId[underlying].ProviderName));
            }
            next = page.NextToken;
        } while (!string.IsNullOrEmpty(next));

        return models.OrderBy(m => m.Group).ThenBy(m => m.Name).ToList();
    });

    /// <summary>Null falls through to the default chain: environment, shared profile, or the instance's IAM role.</summary>
    private AWSCredentials? Credentials()
    {
        if (string.IsNullOrEmpty(credentials.AwsAccessKeyId)) return null;
        return string.IsNullOrEmpty(credentials.SessionToken)
            ? new BasicAWSCredentials(credentials.AwsAccessKeyId, credentials.Secret)
            : new SessionAWSCredentials(credentials.AwsAccessKeyId, credentials.Secret, credentials.SessionToken);
    }

    private static async Task<T> GuardAsync<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (AmazonServiceException e) { throw new AiException($"AWS returned an error: {e.Message}", e, e.Retryable is not null || AiException.IsTransientStatus((int)e.StatusCode)); }
        catch (AmazonClientException e) { throw new AiException($"Could not sign in to AWS: {e.Message}", e); }
    }
}
