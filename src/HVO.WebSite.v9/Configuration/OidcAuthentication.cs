using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace HVO.WebSite.v9.Configuration;

internal static class OidcAuthentication
{
    // A distinct scheme gives Keycloak tickets a different Data Protection purpose
    // from the legacy cookie, even when the deployment keeps the same key ring.
    public const string CookieScheme = "HvoOidcCookie";
    public const string OidcScheme = OpenIdConnectDefaults.AuthenticationScheme;

    public static void AddOidcAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication(options =>
        {
            options.DefaultScheme = CookieScheme;
            options.DefaultChallengeScheme = OidcScheme;
        })
        .AddCookie(CookieScheme, options => options.ForwardDefaultSelector = ApiBearerAuthentication.SelectApiScheme)
        .AddOpenIdConnect(OidcScheme, _ => { });

        services.AddOptions<OpenIdConnectOptions>(OidcScheme).Configure<IConfiguration>((options, configuration) =>
        {
            var settings = OidcSettings.Load(configuration);
            options.ForwardDefaultSelector = ApiBearerAuthentication.SelectApiScheme;
            options.Authority = settings.Authority;
            options.MetadataAddress = string.IsNullOrWhiteSpace(settings.MetadataAddress) ? null : settings.MetadataAddress;
            options.ClientId = settings.ClientId;
            options.ClientSecret = settings.LoadClientSecret();
            options.CallbackPath = settings.CallbackPath;
            options.SignedOutCallbackPath = settings.SignedOutCallbackPath;
            options.RemoteSignOutPath = PathString.Empty;
            options.RequireHttpsMetadata = settings.RequireHttpsMetadata;
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.UsePkce = true;
            options.SaveTokens = false;
            options.MapInboundClaims = false;
            options.TokenValidationParameters.NameClaimType = settings.NameClaimType;
            options.TokenValidationParameters.RoleClaimType = settings.RoleClaimType;
            options.Events.OnTokenValidated = context =>
            {
                if (context.Principal?.Identity is ClaimsIdentity identity && string.IsNullOrWhiteSpace(identity.Name))
                {
                    var name = identity.FindFirst("name")?.Value;
                    if (string.IsNullOrWhiteSpace(name))
                        name = identity.FindFirst("sub")?.Value;

                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        var blankName = identity.FindFirst(identity.NameClaimType);
                        if (blankName is not null)
                            identity.RemoveClaim(blankName);
                        identity.AddClaim(new Claim(identity.NameClaimType, name));
                    }
                }

                return Task.CompletedTask;
            };
            options.Events.OnRedirectToIdentityProviderForSignOut = context =>
            {
                // Keycloak accepts client_id with the registered post-logout callback.
                // It can ask the user to confirm without an ID token hint.
                context.ProtocolMessage.ClientId = settings.ClientId;
                return Task.CompletedTask;
            };
        }).ValidateOnStart();
    }
}
