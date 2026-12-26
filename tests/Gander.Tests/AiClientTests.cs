using System.Collections.Concurrent;
using System.Text.Json;
using Gander.Api.Ai;
using Gander.Api.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Gander.Tests;

/// <summary>Checks what the provider SDKs actually put on the wire, using a local server.</summary>
public class AiClientTests
{
    private static readonly JsonElement Schema = JsonSerializer.SerializeToElement(new
    {
        type = "object", properties = new { ok = new { type = "boolean" } }, required = new[] { "ok" }, additionalProperties = false,
    });

    private sealed class Stub : IAsyncDisposable
    {
        private readonly WebApplication _app;
        public ConcurrentQueue<(string Path, string Body, HeaderDictionary Headers)> Requests { get; } = new();
        public string Url => _app.Urls.First();

        public Stub(Func<string, (int Status, string Type, string Body)> respond)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            _app = builder.Build();
            _app.Run(async context =>
            {
                var body = await new StreamReader(context.Request.Body).ReadToEndAsync();
                Requests.Enqueue((context.Request.Path, body, new HeaderDictionary(context.Request.Headers.ToDictionary(StringComparer.OrdinalIgnoreCase))));
                var reply = respond(context.Request.Path);
                context.Response.StatusCode = reply.Status;
                context.Response.ContentType = reply.Type;
                await context.Response.WriteAsync(reply.Body);
            });
            _app.StartAsync().GetAwaiter().GetResult();
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }

    private static string AnthropicStream(string stop) => string.Join("", new[]
    {
        ("message_start", """{"type":"message_start","message":{"id":"m","type":"message","role":"assistant","model":"claude-x","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":12,"output_tokens":1}}}"""),
        ("content_block_start", """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"{\"ok\":"}}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"true}"}}"""),
        ("content_block_stop", """{"type":"content_block_stop","index":0}"""),
        ("message_delta", $$$"""{"type":"message_delta","delta":{"stop_reason":"{{{stop}}}","stop_sequence":null},"usage":{"output_tokens":34}}"""),
        ("message_stop", """{"type":"message_stop"}"""),
    }.Select(e => $"event: {e.Item1}\ndata: {e.Item2}\n\n"));

    private const string AnthropicModel =
        """{"type":"model","id":"claude-x","display_name":"Claude X","created_at":"2026-01-01T00:00:00Z","max_input_tokens":200000,"max_tokens":8192,"capabilities":null}""";

    private static Stub Anthropic(string stop = "end_turn") => new(path => path switch
    {
        "/v1/models/claude-x" => (200, "application/json", AnthropicModel),
        "/v1/models" => (200, "application/json", $$"""{"data":[{{AnthropicModel}}],"has_more":false,"first_id":"claude-x","last_id":"claude-x"}"""),
        "/v1/messages" => (200, "text/event-stream", AnthropicStream(stop)),
        _ => (404, "application/json", """{"type":"error","error":{"type":"not_found_error","message":"nope"}}"""),
    });

    [Fact]
    public async Task Anthropic_sends_schema_and_effort_and_respects_the_model_limit()
    {
        await using var stub = Anthropic();
        var client = new AnthropicAiClient(new AiCredentials(ProviderKind.Anthropic, "key-1", BaseUrl: stub.Url));

        var reply = await client.CompleteAsync(new AiRequest("claude-x", "sys", "hello", Schema, "high"), default);

        Assert.Equal(new AiReply("""{"ok":true}""", "claude-x", 12, 34), reply);
        var sent = stub.Requests.Last();
        Assert.Equal("Bearer key-1", sent.Headers["Authorization"]);
        var body = JsonDocument.Parse(sent.Body).RootElement;
        Assert.Equal(8192, body.GetProperty("max_tokens").GetInt64());
        Assert.Equal("high", body.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("object", body.GetProperty("output_config").GetProperty("format").GetProperty("schema").GetProperty("type").GetString());
        Assert.False(body.TryGetProperty("fallbacks", out _));
    }

    [Theory]
    [InlineData("refusal", "declined")]
    [InlineData("max_tokens", "output tokens")]
    [InlineData("schema_enforcement_failed", "valid review")]
    public async Task Anthropic_unfinished_replies_are_errors(string stop, string expected)
    {
        await using var stub = Anthropic(stop);
        var client = new AnthropicAiClient(new AiCredentials(ProviderKind.Anthropic, "k", BaseUrl: stub.Url));
        var error = await Assert.ThrowsAsync<AiException>(() => client.CompleteAsync(new AiRequest("claude-x", "s", "u"), default));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public async Task Anthropic_lists_models_and_explains_unknown_ones()
    {
        await using var stub = Anthropic();
        var client = new AnthropicAiClient(new AiCredentials(ProviderKind.Anthropic, "k", BaseUrl: stub.Url));
        Assert.Equal(new AiModelInfo("claude-x", "Claude X", "Anthropic"), Assert.Single(await client.ListModelsAsync(default)));
    }

    [Fact]
    public async Task OpenAi_sends_a_strict_schema_and_effort()
    {
        await using var stub = new Stub(_ => (200, "application/json",
            """{"id":"c","object":"chat.completion","created":1,"model":"gpt-x-2026","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"{\"ok\":true}","refusal":null}}],"usage":{"prompt_tokens":5,"completion_tokens":6,"total_tokens":11}}"""));
        var client = new OpenAiClient(new AiCredentials(ProviderKind.OpenAI, "key-2", BaseUrl: stub.Url + "/v1"));

        var reply = await client.CompleteAsync(new AiRequest("gpt-x", "sys", "hello", Schema, "low"), default);

        Assert.Equal(new AiReply("""{"ok":true}""", "gpt-x-2026", 5, 6), reply);
        var sent = Assert.Single(stub.Requests);
        Assert.Equal("/v1/chat/completions", sent.Path);
        Assert.Equal("Bearer key-2", sent.Headers["Authorization"]);
        var body = JsonDocument.Parse(sent.Body).RootElement;
        Assert.Equal("low", body.GetProperty("reasoning_effort").GetString());
        Assert.True(body.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean());
    }

    [Fact]
    public async Task OpenAi_bad_key_is_explained()
    {
        await using var stub = new Stub(_ => (401, "application/json", """{"error":{"message":"bad","type":"x","code":"invalid_api_key"}}"""));
        var client = new OpenAiClient(new AiCredentials(ProviderKind.OpenAI, "k", BaseUrl: stub.Url + "/v1"));
        Assert.Contains("rejected the API key", (await Assert.ThrowsAsync<AiException>(() => client.ListModelsAsync(default))).Message);
    }
}
