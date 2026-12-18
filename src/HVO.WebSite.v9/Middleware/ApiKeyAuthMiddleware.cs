using HVO.Edge.Contracts;
using HVO.WebSite.v9.Configuration;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using HVO.DataModels.Data;
using HVO.DataModels.Models.V9;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace HVO.WebSite.v9.Middleware;

/// <summary>
/// Authenticates API requests that present an X-Api-Key header or a prefixed bearer key.
/// The key is SHA-256 hashed and looked up in the v9.ApiKey table.
/// A short-lived memory cache retains claims. User keys require a current owner check.
/// </summary>
public class ApiKeyAuthMiddleware
{
    internal const string AuthScheme = "ApiKey";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

    private readonly RequestDelegate _next;
    private readonly IMemoryCache _cache;
    private readonly ILogger<ApiKeyAuthMiddleware> _logger;
    private readonly TimeProvider _timeProvider;

    public ApiKeyAuthMiddleware(
        RequestDelegate next,
        IMemoryCache cache,
        ILogger<ApiKeyAuthMiddleware> logger,
        TimeProvider timeProvider)
    {
        _next = next;
        _cache = cache;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    public async Task InvokeAsync(HttpContext context, HvoV9DbContext db)
    {
        if (ApiBearerAuthentication.SelectApiScheme(context) is null)
        {
            await _next(context);
            return;
        }

        var headerKey = context.Request.Headers[GatewayApiKeyMatcher.HeaderName].ToString().Trim();
        var bearer = ApiBearerAuthentication.GetBearerCredential(context.Request);
        var prefixedBearer = bearer is not null && GatewayApiKeyMatcher.HasBearerPrefix(bearer);
        var hasAuthorization = !string.IsNullOrWhiteSpace(context.Request.Headers.Authorization);
        if (headerKey.Length > 0 && hasAuthorization)
        {
            await RejectAsync(context, "Present a single API credential.");
            return;
        }

        var rawKey = prefixedBearer ? bearer! : headerKey;
        if (rawKey.Length == 0)
        {
            if ((hasAuthorization || RequiresAuthentication(context)) && context.User.Identity?.IsAuthenticated != true)
            {
                await RejectAsync(context, "Missing or invalid API credential.");
                return;
            }

            await _next(context);
            return;
        }

        var keyHash = HashKey(rawKey);
        var cacheKey = $"apikey:{keyHash}";

        if (!_cache.TryGetValue(cacheKey, out CachedAuthentication? authentication)
            || authentication is null
            || authentication.ValidUntil <= _timeProvider.GetUtcNow()
            || !await HasCurrentOwnerAsync(db, authentication.KeyId, authentication.OwnerId, context.RequestAborted))
        {
            authentication = await BuildAuthenticationAsync(db, keyHash, context.RequestAborted);

            // MemoryCache may use a different clock. The explicit deadline above is
            // authoritative, including in tests that advance only the injected clock.
            var remaining = authentication.ValidUntil - _timeProvider.GetUtcNow();
            if (remaining > TimeSpan.Zero)
            {
                _cache.Set(cacheKey, authentication, remaining);
            }
            else
            {
                _cache.Remove(cacheKey);
            }
        }

        // Recheck after the database work too: a credential may expire while its
        // principal/LastUsedAt is being loaded, and equality means expired.
        if (authentication.Principal is null
            || authentication.ExpiresAt is { } expiry && expiry <= _timeProvider.GetUtcNow())
        {
            _logger.LogWarning("Invalid or inactive API key presented from {RemoteIp}", context.Connection.RemoteIpAddress);
            await RejectAsync(context, "Invalid or inactive API key.");
            return;
        }

        context.User = authentication.Principal;
        await _next(context);
    }

    private async Task<CachedAuthentication> BuildAuthenticationAsync(HvoV9DbContext db, string keyHash, CancellationToken ct)
    {
        var apiKey = await db.ApiKeys.AsNoTracking()
            .Include(k => k.Claims)
            .Include(k => k.Owner)
            .FirstOrDefaultAsync(k => k.KeyHash == keyHash && k.IsActive, ct);

        var now = _timeProvider.GetUtcNow();
        // ExpiresAt is stored UTC; SQL datetime2 materializes it as Unspecified.
        DateTimeOffset? expiresAt = apiKey?.ExpiresAt is { } value
            ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc))
            : null;
        if (apiKey is null || expiresAt is { } expiry && expiry <= now)
            return new(null, expiresAt, now.AddSeconds(30), null);

        // Do not cache a disabled or orphaned User principal. A repaired association
        // can authenticate on the next request.
        if (apiKey.Type == ApiKeyType.User && (apiKey.OwnerId is null || apiKey.Owner?.IsEnabled != true))
            return new(null, expiresAt, now, null);

        await UpdateLastUsedAsync(db, apiKey, ct);

        var ownerId = apiKey.Type == ApiKeyType.User ? apiKey.OwnerId : null;
        if (!await HasCurrentOwnerAsync(db, apiKey.Id, ownerId, ct))
            return new(null, expiresAt, now, null);

        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, apiKey.Name),
            new("api_key_id", apiKey.Id.ToString()),
            new("api_key_type", apiKey.Type.ToString())
        };

        foreach (var claim in apiKey.Claims)
        {
            claims.Add(new Claim(claim.ClaimType, claim.ClaimValue));
        }

        // For User-type keys, attach OIDC owner metadata
        if (apiKey.Type == ApiKeyType.User && apiKey.Owner is not null)
        {
            claims.Add(new Claim(ClaimTypes.NameIdentifier, apiKey.Owner.SubjectId));
            claims.Add(new Claim("sub", apiKey.Owner.SubjectId));
            if (apiKey.Owner.Email is not null)
                claims.Add(new Claim(ClaimTypes.Email, apiKey.Owner.Email));
            if (apiKey.Owner.DisplayName is not null)
                claims.Add(new Claim("display_name", apiKey.Owner.DisplayName));
        }

        var identity = new ClaimsIdentity(claims, AuthScheme);
        var validUntil = now.Add(CacheTtl);
        if (expiresAt is { } deadline && deadline < validUntil)
            validUntil = deadline;
        return new(new ClaimsPrincipal(identity), expiresAt, validUntil, ownerId, apiKey.Id);
    }

    private static async Task<bool> HasCurrentOwnerAsync(HvoV9DbContext db, Guid keyId, Guid? ownerId, CancellationToken ct) =>
        ownerId is null || await db.ApiKeys.AsNoTracking()
            .AnyAsync(k => k.Id == keyId && k.IsActive && k.Type == ApiKeyType.User
                && k.OwnerId == ownerId && k.Owner!.IsEnabled, ct);

    private static Task RejectAsync(HttpContext context, string message)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = "Bearer";
        return context.Response.WriteAsync(message, context.RequestAborted);
    }

    private async Task UpdateLastUsedAsync(HvoV9DbContext db, ApiKey apiKey, CancellationToken ct)
    {
        try
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var keys = db.ApiKeys.Where(k => k.Id == apiKey.Id);
            if (apiKey.Type == ApiKeyType.User)
            {
                // Keep the owner check in the update predicate in case it changed
                // after the principal was loaded.
                keys = keys.Where(k => k.IsActive && k.Type == ApiKeyType.User
                    && k.OwnerId == apiKey.OwnerId && k.Owner!.IsEnabled);
            }

            await keys.ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAt, now), ct);
        }
        catch (Exception ex)
        {
            // Non-critical — don't fail the request
            _logger.LogDebug(ex, "Failed to update LastUsedAt for API key {ApiKeyId}", apiKey.Id);
        }
    }

    public static string HashKey(string rawKey)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawKey));
        return Convert.ToHexStringLower(bytes);
    }

    private sealed record CachedAuthentication(
        ClaimsPrincipal? Principal,
        DateTimeOffset? ExpiresAt,
        DateTimeOffset ValidUntil,
        Guid? OwnerId,
        Guid KeyId = default);

    private static bool RequiresAuthentication(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        return endpoint?.Metadata.GetMetadata<IAllowAnonymous>() is null
            && endpoint?.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0;
    }
}
