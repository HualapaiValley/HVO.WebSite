namespace HVO.WebSite.v9.Configuration;

internal sealed class ApiBearerSettings
{
    public bool Enabled { get; init; }
    public string Authority { get; init; } = "";
    public string? MetadataAddress { get; init; }
    public bool RequireHttpsMetadata { get; init; } = true;
    public string? ValidAudience { get; init; }
    public string[] ValidAudiences { get; init; } = [];
    public Dictionary<string, Guid> LegacySourceOwners { get; init; } = new(StringComparer.Ordinal);

    public static ApiBearerSettings Load(IConfiguration configuration)
    {
        ApiBearerSettings settings;
        try
        {
            settings = configuration.GetSection("ApiBearer").Get<ApiBearerSettings>() ?? new();
        }
        catch (InvalidOperationException)
        {
            throw new InvalidOperationException("ApiBearer settings contain an invalid value.");
        }

        if (!settings.Enabled)
            return settings;

        if (!settings.IsProviderUri(settings.Authority))
            throw new InvalidOperationException("ApiBearer:Authority must be an absolute issuer URL with the configured transport security.");
        if (!string.IsNullOrWhiteSpace(settings.MetadataAddress) && !settings.IsProviderUri(settings.MetadataAddress))
            throw new InvalidOperationException("ApiBearer:MetadataAddress must be an absolute discovery URL with the configured transport security.");

        var audiences = settings.ValidAudience is null
            ? settings.ValidAudiences
            : [settings.ValidAudience, .. settings.ValidAudiences];
        if (audiences.Length == 0 || audiences.Any(audience =>
            string.IsNullOrWhiteSpace(audience) || audience.Any(char.IsWhiteSpace)))
            throw new InvalidOperationException("ApiBearer requires an explicit, non-empty ValidAudience or ValidAudiences.");
        if (audiences.Contains(configuration["Oidc:ClientId"], StringComparer.Ordinal))
            throw new InvalidOperationException("ApiBearer audiences must be distinct from the interactive OIDC client ID.");
        if (settings.LegacySourceOwners.Any(binding => string.IsNullOrWhiteSpace(binding.Key) || binding.Value == Guid.Empty))
            throw new InvalidOperationException("ApiBearer:LegacySourceOwners requires a subject and a nonempty API key ID for each binding.");

        return settings;
    }

    private bool IsProviderUri(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsWellFormedOriginalString()
        && (uri.Scheme == Uri.UriSchemeHttps || !RequireHttpsMetadata && uri.Scheme == Uri.UriSchemeHttp)
        && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);
}
