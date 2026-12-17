using Microsoft.Extensions.Configuration;

namespace HVO.WebSite.v9.Configuration;

internal static class HostConfigurationPrecedence
{
    public const string DatabaseConnectionName = "HualapaiValleyObservatory";

    public sealed record DataProtectionSettings(
        string? ApplicationName,
        string? KeysDirectory,
        string? BlobUri,
        string? KeyIdentifier);

    public static void Restore(ConfigurationManager configuration, string? hostDatabaseConnection)
    {
        // Never allow the legacy Key Vault value to become a database fallback.
        // The normal database registration will fail startup when this is blank.
        configuration[$"ConnectionStrings:{DatabaseConnectionName}"] = hostDatabaseConnection ?? string.Empty;
    }

    public static DataProtectionSettings CaptureDataProtection(IConfiguration configuration)
    {
        return new DataProtectionSettings(
            configuration["DataProtection:ApplicationName"],
            configuration["DataProtection:KeysDirectory"],
            configuration["DataProtection:BlobUri"],
            configuration["DataProtection:KeyIdentifier"]);
    }

    public static void RestoreDataProtection(
        ConfigurationManager configuration,
        DataProtectionSettings hostSettings)
    {
        if (!string.IsNullOrWhiteSpace(hostSettings.ApplicationName))
            configuration["DataProtection:ApplicationName"] = hostSettings.ApplicationName;
        if (string.IsNullOrWhiteSpace(hostSettings.KeysDirectory) && string.IsNullOrWhiteSpace(hostSettings.BlobUri))
        {
            return;
        }

        configuration["DataProtection:KeysDirectory"] = hostSettings.KeysDirectory;
        configuration["DataProtection:BlobUri"] = hostSettings.BlobUri;
        configuration["DataProtection:KeyIdentifier"] = hostSettings.KeyIdentifier;
    }

    public static Dictionary<string, string?> CaptureOidc(IConfiguration configuration) =>
        configuration.GetSection(OidcSettings.SectionName).AsEnumerable()
            .ToDictionary(setting => setting.Key, setting => setting.Value, StringComparer.OrdinalIgnoreCase);

    public static void RestoreOidc(ConfigurationManager configuration, IReadOnlyDictionary<string, string?> hostSettings)
    {
        // OIDC belongs to the host. Clear settings introduced solely by the vault
        // as well as restoring values it overrode.
        var keys = configuration.GetSection(OidcSettings.SectionName).AsEnumerable().Select(setting => setting.Key).ToArray();
        foreach (var key in keys)
            configuration[key] = hostSettings.GetValueOrDefault(key);
    }
}
