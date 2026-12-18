using System.Security.Claims;
using HVO.Edge.Contracts;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace HVO.WebSite.v9.Configuration;

internal static class ApiBearerAuthentication
{
    public const string Scheme = JwtBearerDefaults.AuthenticationScheme;
    internal const string LegacySourceOwnerClaim = "hvo:legacy-source-owner";

    public static string? SelectApiScheme(HttpContext context) =>
        context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ? Scheme : null;

    public static string? GetBearerCredential(HttpRequest request)
    {
        var header = request.Headers.Authorization;
        const string prefix = "Bearer ";
        return header.Count == 1 && header[0] is { } value && value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? value[prefix.Length..].Trim()
            : null;
    }

    public static void AddApiBearerAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication().AddJwtBearer(Scheme, _ => { });
        services.AddOptions<JwtBearerOptions>(Scheme).Configure<IConfiguration>((options, configuration) =>
        {
            var settings = ApiBearerSettings.Load(configuration);
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.SaveToken = false;
            options.Events.OnMessageReceived = context =>
            {
                var bearer = GetBearerCredential(context.Request);
                if (!settings.Enabled || string.IsNullOrEmpty(bearer)
                    || GatewayApiKeyMatcher.HasBearerPrefix(bearer)
                    || !string.IsNullOrWhiteSpace(context.Request.Headers[GatewayApiKeyMatcher.HeaderName]))
                {
                    context.NoResult();
                }
                else
                {
                    context.Token = bearer;
                }
                return Task.CompletedTask;
            };

            if (!settings.Enabled)
                return;

            options.Authority = settings.Authority;
            if (!string.IsNullOrWhiteSpace(settings.MetadataAddress))
                options.MetadataAddress = settings.MetadataAddress;
            options.RequireHttpsMetadata = settings.RequireHttpsMetadata;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                AuthenticationType = Scheme,
                ValidateIssuer = true,
                // Discovery supplies keys. The configured authority is the sole trusted issuer.
                IssuerValidator = (issuer, _, _) => string.Equals(issuer, settings.Authority, StringComparison.Ordinal)
                    ? issuer
                    : throw new SecurityTokenInvalidIssuerException("Invalid API token issuer."),
                ValidateAudience = true,
                IgnoreTrailingSlashWhenValidatingAudience = false,
                ValidAudience = settings.ValidAudience ?? string.Empty,
                ValidAudiences = settings.ValidAudiences,
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ClockSkew = TimeSpan.Zero
            };
            options.Events.OnTokenValidated = context =>
            {
                if (context.Principal?.Identity is ClaimsIdentity identity)
                {
                    var scopeClaims = identity.Claims.Where(claim => string.Equals(claim.Type, "scope", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(claim.Type, "scp", StringComparison.OrdinalIgnoreCase)).ToArray();
                    var scopes = scopeClaims.Where(claim => claim.Type is "scope" or "scp")
                        .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        .Distinct(StringComparer.Ordinal);
                    foreach (var claim in scopeClaims)
                        identity.RemoveClaim(claim);
                    foreach (var scope in scopes)
                        identity.AddClaim(new Claim("scope", scope));

                    // Only server configuration can bind a token subject to a legacy
                    // reservation. An incoming claim cannot impersonate a binding.
                    foreach (var claim in identity.FindAll(LegacySourceOwnerClaim).ToArray())
                        identity.RemoveClaim(claim);
                    var subjects = identity.Claims.Where(claim => claim.Type == "sub").Take(2).ToArray();
                    if (subjects.Length == 1 && settings.LegacySourceOwners.TryGetValue(subjects[0].Value, out var owner))
                        identity.AddClaim(new Claim(LegacySourceOwnerClaim, owner.ToString()));
                }
                return Task.CompletedTask;
            };
        }).ValidateOnStart();
    }
}
