using FluentAssertions;
using HVO.WebSite.v9.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HVO.WebSite.UnitTests;

[TestClass]
public sealed class HostConfigurationPrecedenceTests
{
    [TestMethod]
    public void RestoreOidc_PreservesHostSettingsAndDiscardsVaultOnlyValues()
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Oidc:Authority"] = "https://host.example.invalid/realms/hvo",
            ["Oidc:ClientSecretFile"] = "/run/secrets/client",
        });
        var host = HostConfigurationPrecedence.CaptureOidc(configuration);
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Oidc:Authority"] = "https://vault.example.invalid",
            ["Oidc:ClientSecretFile"] = "",
            ["Oidc:ClientSecret"] = "vault-only",
        });

        HostConfigurationPrecedence.RestoreOidc(configuration, host);

        configuration["Oidc:Authority"].Should().Be("https://host.example.invalid/realms/hvo");
        configuration["Oidc:ClientSecretFile"].Should().Be("/run/secrets/client");
        configuration["Oidc:ClientSecret"].Should().BeNull();
    }

    [TestMethod]
    public void Restore_KeepsHostDatabaseConnectionAboveLaterCloudProvider()
    {
        const string localConnection = "Server=mssql;Database=HualapaiValleyObservatory;";
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{HostConfigurationPrecedence.DatabaseConnectionName}"] = "Server=cloud.database.windows.net;",
        });

        HostConfigurationPrecedence.Restore(configuration, localConnection);

        configuration.GetConnectionString(HostConfigurationPrecedence.DatabaseConnectionName).Should().Be(localConnection);
    }

    [TestMethod]
    public void Restore_BlankHostConnectionDisablesCloudDatabaseFallback()
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{HostConfigurationPrecedence.DatabaseConnectionName}"] = "Server=cloud.database.windows.net;",
        });

        HostConfigurationPrecedence.Restore(configuration, null);

        configuration.GetConnectionString(HostConfigurationPrecedence.DatabaseConnectionName).Should().BeEmpty();
    }

    [TestMethod]
    public void RestoreDataProtection_KeepsMountedRepositoryAboveLaterCloudProvider()
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataProtection:ApplicationName"] = "HVO.WebSite.v9",
            ["DataProtection:KeysDirectory"] = "/mounted/keys",
            ["DataProtection:BlobUri"] = string.Empty,
            ["DataProtection:KeyIdentifier"] = "https://current.vault.azure.net/keys/data-protection",
        });
        var hostSettings = HostConfigurationPrecedence.CaptureDataProtection(configuration);
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataProtection:ApplicationName"] = "LegacyApplication",
            ["DataProtection:KeysDirectory"] = string.Empty,
            ["DataProtection:BlobUri"] = "https://legacy.blob.core.windows.net/keys.xml",
            ["DataProtection:KeyIdentifier"] = "https://legacy.vault.azure.net/keys/data-protection",
        });

        HostConfigurationPrecedence.RestoreDataProtection(configuration, hostSettings);

        configuration["DataProtection:ApplicationName"].Should().Be("HVO.WebSite.v9");
        configuration["DataProtection:KeysDirectory"].Should().Be("/mounted/keys");
        configuration["DataProtection:BlobUri"].Should().BeEmpty();
        configuration["DataProtection:KeyIdentifier"].Should().Be("https://current.vault.azure.net/keys/data-protection");
    }

    [TestMethod]
    public void RestoreDataProtection_PreservesProviderProtectorForHostBlobRepository()
    {
        var configuration = new ConfigurationManager();
        const string blobUri = "https://host.blob.core.windows.net/rings/keys.xml";
        const string keyIdentifier = "https://cloud.vault.azure.net/keys/data-protection";
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataProtection:BlobUri"] = blobUri,
            ["DataProtection:KeysDirectory"] = "",
            ["DataProtection:KeyIdentifier"] = "",
        });
        var hostSettings = HostConfigurationPrecedence.CaptureDataProtection(configuration);
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataProtection:KeyIdentifier"] = keyIdentifier,
        });

        HostConfigurationPrecedence.RestoreDataProtection(configuration, hostSettings);

        configuration["DataProtection:BlobUri"].Should().Be(blobUri);
        configuration["DataProtection:KeyIdentifier"].Should().Be(keyIdentifier);
        var configure = () => HVO.WebSite.v9.Program.ConfigureDataProtection(new ServiceCollection(), configuration);
        configure.Should().NotThrow();
    }

    [TestMethod]
    public void RestoreDataProtection_LeavesProviderRepositoryAndApplicationNameWhenNoHostMountIsConfigured()
    {
        var configuration = new ConfigurationManager();
        configuration["DataProtection:ApplicationName"] = "HVO.WebSite.v9";
        var hostSettings = HostConfigurationPrecedence.CaptureDataProtection(configuration);
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataProtection:ApplicationName"] = "ProviderApplication",
            ["DataProtection:BlobUri"] = "https://cloud.blob.core.windows.net/rings/keys.xml",
            ["DataProtection:KeyIdentifier"] = "https://cloud.vault.azure.net/keys/data-protection",
        });

        HostConfigurationPrecedence.RestoreDataProtection(configuration, hostSettings);

        configuration["DataProtection:ApplicationName"].Should().Be("ProviderApplication");
        configuration["DataProtection:BlobUri"].Should().Be("https://cloud.blob.core.windows.net/rings/keys.xml");
        configuration["DataProtection:KeyIdentifier"].Should().Be("https://cloud.vault.azure.net/keys/data-protection");
    }
}
