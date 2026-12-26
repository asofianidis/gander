using Gander.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Infrastructure;

public static class HealthCheck
{
    private const string Path = "/healthz";

    public static void MapHealthCheck(this WebApplication app) => app.MapGet(Path, async (GanderDb db, ILogger<GanderDb> log, CancellationToken ct) =>
    {
        try
        {
            await db.Settings.AnyAsync(ct);
            return Results.Text("ok");
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogError(e, "Health check failed");
            return Results.Text("The database cannot be read.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    });

    /// <summary>Asks the running app from inside its container, whose image has no curl.</summary>
    /// <returns>The exit code.</returns>
    public static async Task<int> AskAsync()
    {
        var port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';')[0] is { Length: > 0 } p ? p : "8080";
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            using var response = await http.GetAsync($"http://localhost:{port}{Path}");
            Console.WriteLine(await response.Content.ReadAsStringAsync());
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            Console.WriteLine(e.Message);
            return 1;
        }
    }
}
