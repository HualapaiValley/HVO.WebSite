using System.Diagnostics;
using FluentAssertions;
using HVO.WebSite.v9.Configuration;

namespace HVO.WebSite.UnitTests;

[TestClass]
public sealed class OidcSettingsTests
{
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" \t")]
    public void BlankSecretFileSettingAllowsInlineSecret(string? path)
    {
        var settings = new OidcSettings { ClientSecretFile = path, ClientSecret = "test-inline" };
        settings.LoadClientSecret().Should().Be("test-inline");
    }

    [TestMethod]
    public void SecretFileWinsOverInlineValue()
    {
        using var directory = new SecretDirectory();
        var path = Path.Combine(directory.Location, "client");
        File.WriteAllText(path, "test-file\r\n");

        var settings = new OidcSettings { ClientSecretFile = path, ClientSecret = "test-inline" };
        settings.LoadClientSecret().Should().Be("test-file");
    }

    [TestMethod]
    public async Task LinuxRejectsNamedPipeWithoutWaitingForWriter()
    {
        if (!OperatingSystem.IsLinux())
            return;

        using var directory = new SecretDirectory();
        var path = Path.Combine(directory.Location, "client-fifo");
        using var process = Process.Start(new ProcessStartInfo("mkfifo") { ArgumentList = { path } })!;
        await process.WaitForExitAsync();
        process.ExitCode.Should().Be(0);

        var settings = new OidcSettings { ClientSecretFile = path, ClientSecret = "test-inline" };
        var read = () => Task.Run(settings.LoadClientSecret).WaitAsync(TimeSpan.FromSeconds(3));
        var error = await read.Should().ThrowExactlyAsync<InvalidOperationException>();
        error.Which.Message.Should().Be("Oidc:ClientSecretFile must refer to a readable, non-empty regular file.");
    }

    private sealed class SecretDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("hvo-oidc-");

        public string Location => directory.FullName;

        public void Dispose() => directory.Delete(recursive: true);
    }
}
