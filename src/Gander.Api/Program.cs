using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Gander.Api.Ai;
using Gander.Api.Alerts;
using Gander.Api.Analytics;
using Gander.Api.Auth;
using Gander.Api.Data;
using Gander.Api.GitHub;
using Gander.Api.Infrastructure;
using Gander.Api.Replies;
using Gander.Api.Reviews;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

if (args is ["healthcheck"]) return await HealthCheck.AskAsync();
if (args is ["backup"]) return await Backup.RunAsync();

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables("GANDER_");

var services = builder.Services;

// Paths are resolved from the final configuration, so tests and environment variables can override them.
static string DataDir(IServiceProvider sp)
{
    var env = sp.GetRequiredService<IHostEnvironment>();
    var dir = Path.GetFullPath(sp.GetRequiredService<IConfiguration>()["DataDir"] ?? ".data", env.ContentRootPath);
    return Directory.CreateDirectory(dir).FullName;
}

services.AddDbContext<GanderDb>((sp, o) => o.UseSqlite($"Data Source={Path.Combine(DataDir(sp), "gander.db")}"));
services.AddDataProtection().SetApplicationName("Gander");
services.AddOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>()
    .Configure<IServiceProvider>((o, sp) =>
        o.XmlRepository = new Microsoft.AspNetCore.DataProtection.Repositories.FileSystemXmlRepository(
            Directory.CreateDirectory(Path.Combine(DataDir(sp), "keys")), sp.GetRequiredService<ILoggerFactory>()));
services.AddSingleton<SecretProtector>();
services.AddMemoryCache();
services.AddHttpContextAccessor();
services.AddScoped<Access>();
services.AddHttpClient<GitHubClient>();
services.AddScoped<GitHubConnection>();
services.AddSingleton<IAiClientFactory, AiClientFactory>();
services.AddSingleton<ReviewSignal>();
services.AddSingleton<RunningReviews>();
services.AddScoped<SpendBudget>();
services.AddScoped<ModelChoice>();
// The address is a secret and the default loggers write it out. Redirects are off so it only goes where the admin said.
services.AddHttpClient<AlertSender>(c => c.Timeout = TimeSpan.FromSeconds(10)).RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
services.AddScoped<ReviewQueue>();
services.AddScoped<FindingTracker>();
services.AddScoped<CheckRuns>();
services.AddScoped<PullTracker>();
services.AddScoped<ReviewRunner>();
services.AddHostedService<ReviewWorker>();
services.AddHostedService<CheckRunWorker>();
services.AddSingleton<ReplySignal>();
services.AddScoped<ReplyRunner>();
services.AddHostedService<ReplyWorker>();
services.AddHostedService<FeedbackSync>();
services.AddScoped<Retention>();
services.AddHostedService<RetentionWorker>();
services.AddSingleton<PullRequestPoller>();
services.AddHostedService(sp => sp.GetRequiredService<PullRequestPoller>());

services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false)));
services.AddProblemDetails();
services.AddExceptionHandler<UserFacingExceptionHandler>();

services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "gander";
    o.Cookie.HttpOnly = true;
    // Lax, not Strict: the redirect back from GitHub must arrive signed in.
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.ExpireTimeSpan = TimeSpan.FromDays(14);
    o.Events.OnValidatePrincipal = AuthEndpoints.ValidateSessionAsync;
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
}).AddSingleSignOn(builder.Configuration);
services.AddAuthorization();

services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();
await DatabaseInitializer.InitializeAsync(app.Services);

if (args is ["reset-password", var email])
{
    var password = await AuthEndpoints.ResetPasswordAsync(app.Services, email);
    Console.WriteLine(password is null ? $"Nobody has the email {email}." : $"New password for {email}: {password}");
    return password is null ? 1 : 0;
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthCheck();
app.MapAuth();
app.MapGitHubWebhook();

// Everything in this group needs a session, and writes need an admin unless marked otherwise.
var api = app.MapGroup("/api").RequireAuthorization().AddEndpointFilter(async (context, next) =>
{
    var http = context.HttpContext;
    var (access, endpoint) = (http.RequestServices.GetRequiredService<Access>(), http.GetEndpoint());
    return (HttpMethods.IsGet(http.Request.Method) ? access.IsAdmin || endpoint?.Metadata.GetMetadata<Audit.AdminOnly>() is null : await access.CanWriteAsync(endpoint))
        ? await next(context)
        : Results.Problem("You do not have permission to do that.", statusCode: 403);
}).AddEndpointFilter(Audit.FilterAsync);
api.MapUsers();
api.MapGitHub();
api.MapRepositories();
api.MapProviders();
api.MapPrompts();
api.MapReviews();
api.MapComparisons();
api.MapAlerts();
api.MapAnalytics();
api.MapAudit();

app.Map("/api/{**path}", () => Results.NotFound());
app.MapFallbackToFile("index.html");

app.Run();
return 0;

public partial class Program;
