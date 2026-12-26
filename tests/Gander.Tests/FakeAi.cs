using System.Collections.Concurrent;
using Gander.Api.Ai;

namespace Gander.Tests;

/// <summary>A model that says whatever the test tells it to.</summary>
public class FakeAi : IAiClientFactory, IAiClient
{
    public const string Clean = """{"summary":"Looks good.","risk":"low","findings":[]}""";

    public ConcurrentQueue<AiRequest> Requests { get; } = new();
    public Func<AiRequest, Task<string>> Reply { get; set; } = _ => Task.FromResult(Clean);

    /// <summary>Runs before each reply, and is cancelled with the review.</summary>
    public Func<CancellationToken, Task>? Stall { get; set; }

    public static string WithFinding(int? line, string severity = "major", string path = "src/app.cs", int? start = null, string title = "Null deref") =>
        $$"""
        {"summary":"Adds a thing.","risk":"medium","findings":[{"path":"{{path}}","start_line":{{start?.ToString() ?? "null"}},"line":{{line?.ToString() ?? "null"}},
        "severity":"{{severity}}","category":"bug","title":"{{title}}","body":"Crashes for @octocat.","suggestion":"fixed();"}]}
        """;

    public IAiClient Create(AiCredentials credentials) => this;

    public async Task<AiReply> CompleteAsync(AiRequest request, CancellationToken ct)
    {
        Requests.Enqueue(request);
        if (Stall is not null) await Stall(ct);
        return new AiReply(await Reply(request), request.Model, 1_000_000, 100_000);
    }

    public Task<List<AiModelInfo>> ListModelsAsync(CancellationToken ct) => Task.FromResult(new List<AiModelInfo>());
}
