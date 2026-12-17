namespace HVO.WebSite.v9.Configuration;

internal sealed class OidcSettings
{
    public const string SectionName = "Oidc";

    public string Authority { get; init; } = "";
    public string? MetadataAddress { get; init; }
    public string ClientId { get; init; } = "";
    public string? ClientSecretFile { get; init; }
    public string? ClientSecret { get; init; }
    public string CallbackPath { get; init; } = "/signin-oidc";
    public string SignedOutCallbackPath { get; init; } = "/signout-callback-oidc";
    public bool RequireHttpsMetadata { get; init; } = true;
    public string RoleClaimType { get; init; } = "roles";
    public string NameClaimType { get; init; } = "preferred_username";

    public static OidcSettings Load(IConfiguration configuration)
    {
        OidcSettings settings;
        try
        {
            settings = configuration.GetSection(SectionName).Get<OidcSettings>() ?? new();
        }
        catch (InvalidOperationException)
        {
            throw new InvalidOperationException("Oidc settings contain an invalid value.");
        }

        if (!settings.IsProviderUri(settings.Authority))
            throw new InvalidOperationException("Oidc:Authority requires an absolute provider URL with the configured transport security.");
        if (!string.IsNullOrWhiteSpace(settings.MetadataAddress) && !settings.IsProviderUri(settings.MetadataAddress))
            throw new InvalidOperationException("Oidc:MetadataAddress requires an absolute discovery URL with the configured transport security.");
        if (string.IsNullOrWhiteSpace(settings.ClientId))
            throw new InvalidOperationException("Oidc:ClientId is required.");
        if (!IsCallbackPath(settings.CallbackPath) || !IsCallbackPath(settings.SignedOutCallbackPath)
            || string.Equals(settings.CallbackPath, settings.SignedOutCallbackPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Oidc callback paths must be distinct, local paths without queries or fragments.");
        if (string.IsNullOrWhiteSpace(settings.RoleClaimType) || string.IsNullOrWhiteSpace(settings.NameClaimType))
            throw new InvalidOperationException("Oidc role and name claim types are required.");

        return settings;
    }

    public string LoadClientSecret()
    {
        if (!string.IsNullOrWhiteSpace(ClientSecretFile))
            return OidcSecretFile.Read(ClientSecretFile);

        return !string.IsNullOrWhiteSpace(ClientSecret)
            ? ClientSecret
            : throw new InvalidOperationException("Configure Oidc:ClientSecretFile or Oidc:ClientSecret.");
    }

    private bool IsProviderUri(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.IsWellFormedOriginalString()
        && (uri.Scheme == Uri.UriSchemeHttps || !RequireHttpsMetadata && uri.Scheme == Uri.UriSchemeHttp)
        && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment);

    private static bool IsCallbackPath(string path) =>
        path.Length > 1 && path[0] == '/' && path[1] != '/'
        && !path.Any(char.IsWhiteSpace) && !path.Any(char.IsControl)
        && path.IndexOfAny(['\\', '?', '#', '%']) < 0;
}
