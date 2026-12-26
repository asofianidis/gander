using Gander.Api.Auth;
using Gander.Api.Data;
using Gander.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Gander.Api.Ai;

/// <param name="Id">Set when editing, so blank secrets fall back to the stored ones.</param>
public record ProviderRequest(
    int? Id, string? Name, ProviderKind Kind, string? DefaultModel, string? Secret, string? SessionToken,
    string? AwsAccessKeyId, string? Region, string? BaseUrl, string? Effort, int? FallbackProviderId = null);

public record ProviderDto(
    int Id, string Name, ProviderKind Kind, bool IsDefault, string DefaultModel, bool HasSecret,
    string? AwsAccessKeyId, string? Region, string? BaseUrl, string? Effort, int? FallbackProviderId)
{
    public static ProviderDto From(AiProvider p) => new(p.Id, p.Name, p.Kind, p.IsDefault, p.DefaultModel,
        p.EncryptedSecret is not null, p.AwsAccessKeyId, p.Region, p.BaseUrl, p.Effort, p.FallbackProviderId);
}

public record ModelPriceDto(string Model, double InputPerMillion, double OutputPerMillion);

public static class ProviderEndpoints
{
    private static readonly string[] Efforts = ["low", "medium", "high", "xhigh", "max"];

    public static void MapProviders(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/providers");

        group.MapGet("", async (GanderDb db, Access access) => (await db.Providers.OrderBy(p => p.Name).ToListAsync()).Select(ProviderDto.From)
            // Members choose between providers when comparing, but do not need to know how they are reached.
            .Select(p => access.IsAdmin ? p : p with { AwsAccessKeyId = null, Region = null, BaseUrl = null }));

        group.MapPost("", async (ProviderRequest req, GanderDb db, SecretProtector secrets) =>
        {
            var provider = new AiProvider { Name = "", DefaultModel = "", IsDefault = !await db.Providers.AnyAsync() };
            Apply(provider, req, secrets);
            await SetFallbackAsync(provider, req.FallbackProviderId, db);
            db.Providers.Add(provider);
            await db.SaveChangesAsync();
            return ProviderDto.From(provider);
        }).WithMetadata(new Audited("Added an AI provider"));

        group.MapPut("/{id:int}", async (int id, ProviderRequest req, GanderDb db, SecretProtector secrets) =>
        {
            var provider = await FindAsync(db, id);
            if (provider.Kind != req.Kind) throw new UserFacingException("Add a new provider to use a different service.");
            Apply(provider, req, secrets);
            await SetFallbackAsync(provider, req.FallbackProviderId, db);
            await db.SaveChangesAsync();
            return ProviderDto.From(provider);
        }).WithMetadata(new Audited("Changed the AI provider {0}", (db, id) => db.Providers.Where(p => p.Id == id).Select(p => p.Name)));

        group.MapPost("/{id:int}/default", async (int id, GanderDb db) =>
        {
            await FindAsync(db, id);
            await db.Providers.ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDefault, p => p.Id == id));
            return Results.NoContent();
        }).WithMetadata(new Audited("Made {0} the default AI provider", (db, id) => db.Providers.Where(p => p.Id == id).Select(p => p.Name)));

        group.MapDelete("/{id:int}", async (int id, GanderDb db) =>
        {
            var provider = await FindAsync(db, id);
            // A model picked for this provider means nothing to the one that replaces it.
            await db.Repositories.Where(r => r.ProviderId == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Model, (string?)null));
            await db.Providers.Where(p => p.FallbackProviderId == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.FallbackProviderId, (int?)null));
            db.Providers.Remove(provider);
            if (provider.IsDefault && await db.Providers.OrderBy(p => p.Id).FirstOrDefaultAsync(p => p.Id != id) is { } next)
                next.IsDefault = true;
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).WithMetadata(new Audited("Removed the AI provider {0}", (db, id) => db.Providers.Where(p => p.Id == id).Select(p => p.Name)));

        group.MapGet("/{id:int}/models", async (int id, GanderDb db, SecretProtector secrets, IAiClientFactory factory, CancellationToken ct) =>
            await ListAsync(factory.Create(Credentials(await FindAsync(db, id), secrets)), ct));

        // These two work on unsaved form values, so a key can be checked before it is stored.
        group.MapPost("/models", async (ProviderRequest req, GanderDb db, SecretProtector secrets, IAiClientFactory factory, CancellationToken ct) =>
            await ListAsync(factory.Create(await DraftCredentialsAsync(req, db, secrets)), ct));

        group.MapPost("/test", async (ProviderRequest req, GanderDb db, SecretProtector secrets, IAiClientFactory factory, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.DefaultModel)) throw new UserFacingException("Choose a model to test.");
            var client = factory.Create(await DraftCredentialsAsync(req, db, secrets));
            try
            {
                var reply = await client.CompleteAsync(
                    new AiRequest(req.DefaultModel.Trim(), "You are checking a connection.", "Reply with the single word OK.",
                        Effort: Blank(req.Effort)), ct);
                return new { model = reply.Model };
            }
            catch (AiException e) { throw new UserFacingException(e.Message); }
        });

        api.MapGet("/model-prices", async (GanderDb db) =>
            await db.ModelPrices.OrderBy(p => p.Model).Select(p => new ModelPriceDto(p.Model, p.InputPerMillion, p.OutputPerMillion)).ToListAsync());

        api.MapPut("/model-prices", async (List<ModelPriceDto> prices, GanderDb db) =>
        {
            if (prices.Any(p => string.IsNullOrWhiteSpace(p.Model) || !(p.InputPerMillion >= 0) || !(p.OutputPerMillion >= 0)))
                throw new UserFacingException("Every price needs a model name and amounts of zero or more.");
            if (prices.GroupBy(p => p.Model.Trim()).Any(g => g.Count() > 1))
                throw new UserFacingException("Each model can only be listed once.");
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.ModelPrices.ExecuteDeleteAsync();
            db.ModelPrices.AddRange(prices.Select(p => new ModelPrice
            {
                Model = p.Model.Trim(), InputPerMillion = p.InputPerMillion, OutputPerMillion = p.OutputPerMillion,
            }));
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.NoContent();
        }).WithMetadata(new Audited("Changed model prices"));
    }

    public static AiCredentials Credentials(AiProvider p, SecretProtector secrets) => new(
        p.Kind,
        p.EncryptedSecret is null ? null : secrets.Unprotect(p.EncryptedSecret),
        p.EncryptedSessionToken is null ? null : secrets.Unprotect(p.EncryptedSessionToken),
        p.AwsAccessKeyId, p.Region, p.BaseUrl);

    private static async Task<List<AiModelInfo>> ListAsync(IAiClient client, CancellationToken ct)
    {
        try { return await client.ListModelsAsync(ct); }
        catch (AiException e) { throw new UserFacingException(e.Message); }
    }

    private static async Task<AiCredentials> DraftCredentialsAsync(ProviderRequest req, GanderDb db, SecretProtector secrets)
    {
        var provider = req.Id is { } id
            ? await db.Providers.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id) ?? throw UserFacingException.NotFound("Provider")
            : new AiProvider { Name = "", DefaultModel = "" };
        // Name and model are not needed to connect.
        Apply(provider, req with { Name = "draft", DefaultModel = "draft" }, secrets);
        return Credentials(provider, secrets);
    }

    private static void Apply(AiProvider p, ProviderRequest req, SecretProtector secrets)
    {
        p.Name = Blank(req.Name) ?? throw new UserFacingException("Give the provider a name.");
        p.DefaultModel = Blank(req.DefaultModel) ?? throw new UserFacingException("Choose a default model.");
        p.Kind = req.Kind;
        p.Effort = Blank(req.Effort);
        if (p.Effort is not null && !Efforts.Contains(p.Effort)) throw new UserFacingException("Unknown effort level.");

        if (req.Kind == ProviderKind.Bedrock)
        {
            p.Region = Blank(req.Region) ?? throw new UserFacingException("Choose an AWS region.");
            var accessKey = Blank(req.AwsAccessKeyId);
            if (accessKey is null)
            {
                (p.AwsAccessKeyId, p.EncryptedSecret, p.EncryptedSessionToken) = (null, null, null);
                return;
            }

            // A new access key never pairs with the old secret or session token.
            if (accessKey != p.AwsAccessKeyId || Blank(req.Secret) is not null)
            {
                p.EncryptedSecret = secrets.Protect(Blank(req.Secret) ?? throw new UserFacingException("Enter the secret access key."));
                p.EncryptedSessionToken = Blank(req.SessionToken) is { } token ? secrets.Protect(token) : null;
            }
            p.AwsAccessKeyId = accessKey;
            return;
        }

        var baseUrl = Blank(req.BaseUrl);
        if (baseUrl is not null && !(Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
            throw new UserFacingException("The base URL must start with http:// or https://.");
        // Otherwise editing the URL would send the stored key to a server it was never meant for.
        if (p.EncryptedSecret is not null && baseUrl != p.BaseUrl && Blank(req.Secret) is null)
            throw new UserFacingException("Enter the API key again when changing the base URL.");
        p.BaseUrl = baseUrl;
        if (Blank(req.Secret) is { } secret) p.EncryptedSecret = secrets.Protect(secret);
        if (p.EncryptedSecret is null && (req.Kind == ProviderKind.Anthropic || baseUrl is null))
            throw new UserFacingException("Enter an API key.");
    }

    private static async Task SetFallbackAsync(AiProvider provider, int? fallbackId, GanderDb db)
    {
        if (fallbackId is not null && (fallbackId == provider.Id || !await db.Providers.AnyAsync(p => p.Id == fallbackId)))
            throw new UserFacingException("Choose another provider as the backup.");
        provider.FallbackProviderId = fallbackId;
    }

    private static async Task<AiProvider> FindAsync(GanderDb db, int id) =>
        await db.Providers.FindAsync(id) ?? throw UserFacingException.NotFound("Provider");

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
