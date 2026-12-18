using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using HVO.Edge.Hosting.Authentication;
using HVO.Edge.Hosting.Configuration;
using HVO.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HVO.Edge.Hosting.Tests;

[TestClass]
public sealed class EdgeIngestAuthenticationTests
{
    private const string Secret = "sensitive-loopback-value";
    private const string AccessToken = "sensitive-loopback-token";

    [TestMethod]
    [DataRow(1)]
    [DataRow(600)]
    public async Task TokenCacheRefreshesProactivelyWithOneAcquisitionForConcurrentRequests(int ttl)
    {
        var count = 0;
        var clock = new TestClock();
        await using var server = await LoopbackWebApplication.StartAsync(app =>
        {
            app.MapPost("/token", async (HttpRequest request) =>
            {
                var form = await request.ReadFormAsync();
                var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes("gateway:" + Secret));
                if (request.Headers.Authorization != "Basic " + basic || form["grant_type"] != "client_credentials"
                    || form["scope"] != "ingest:weather ingest:power" || form["audience"] != "api" || form["resource"] != "urn:api")
                    return Results.Unauthorized();

                var generation = Interlocked.Increment(ref count);
                return Token($"{AccessToken}-{generation}", ttl);
            });
        });
        using var directory = new TestDirectory();
        directory.WriteSecret(Secret);
        await using var services = BuildServices(server, directory, clock: clock);
        var provider = services.GetRequiredService<EdgeIngestTokenProvider>();
        var first = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => provider.GetAsync(CancellationToken.None)));
        Assert.AreEqual(1, count);
        Assert.IsTrue(first.All(token => ReferenceEquals(first[0], token)));
        Assert.AreEqual("usable", provider.GetDiagnostics().TokenState);

        clock.Advance(ttl * 0.9 - 0.01);
        Assert.AreSame(first[0], await provider.GetAsync(CancellationToken.None));
        clock.Advance(0.01);
        var refreshed = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => provider.GetAsync(CancellationToken.None)));
        Assert.AreEqual(2, count);
        Assert.AreNotSame(first[0], refreshed[0]);
        Assert.IsTrue(refreshed.All(token => ReferenceEquals(refreshed[0], token)));
        provider.Reject(first[0]);
        Assert.AreSame(refreshed[0], await provider.GetAsync(CancellationToken.None));
    }

    [TestMethod]
    [DataRow(HttpStatusCode.OK)]
    [DataRow(HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.Forbidden)]
    public async Task UnauthorizedRefreshesOnceAndReplaysIdenticalBody(HttpStatusCode replayStatus)
    {
        var count = 0;
        var deliveries = new ConcurrentQueue<(string Authorization, string Body)>();
        await using var server = await LoopbackWebApplication.StartAsync(app =>
        {
            app.MapPost("/token", () => Token($"{AccessToken}-{Interlocked.Increment(ref count)}"));
            app.MapPost("/ingest", async (HttpRequest request) =>
            {
                using var reader = new StreamReader(request.Body);
                var body = await reader.ReadToEndAsync();
                var auth = request.Headers.Authorization.ToString();
                deliveries.Enqueue((auth, body));
                return auth != $"Bearer {AccessToken}-2" ? Results.Unauthorized() : Results.StatusCode((int)replayStatus);
            });
        });
        using var directory = new TestDirectory();
        directory.WriteSecret(Secret);
        await using var services = BuildServices(server, directory);
        var provider = services.GetRequiredService<EdgeIngestTokenProvider>();
        using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(EdgeIngestAuthentication.ClientName);
        using var body = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes("{\"example\":1}")));
        using var response = await client.PostAsync(server.Urls.Single() + "/ingest", body);
        Assert.AreEqual(replayStatus, response.StatusCode);
        Assert.AreEqual(2, count);
        CollectionAssert.AreEqual(
            new[] { ($"Bearer {AccessToken}-1", "{\"example\":1}"), ($"Bearer {AccessToken}-2", "{\"example\":1}") },
            deliveries.ToArray());
        Assert.AreEqual(replayStatus == HttpStatusCode.OK ? null : "ingest_unauthorized", provider.GetDiagnostics().LastErrorCategory);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("directory")]
    [DataRow("empty")]
    [DataRow("placeholder")]
    [DataRow("symlink")]
    [DataRow("fifo")]
    public async Task BadSecretFilesFailAtStartupWithoutDisclosingPath(string fileKind)
    {
        using var directory = new TestDirectory();
        if (fileKind is "fifo" or "symlink" && !OperatingSystem.IsLinux())
            return;

        switch (fileKind)
        {
            case "directory": Directory.CreateDirectory(directory.SecretPath); break;
            case "empty": directory.WriteSecret(" "); break;
            case "placeholder": directory.WriteSecret("REPLACE_ME"); break;
            case "fifo": Assert.AreEqual(0, MkFifo(directory.SecretPath, 0x180)); break;
            case "symlink":
                var target = Path.Combine(directory.Root.FullName, "target");
                await File.WriteAllTextAsync(target, Secret);
                File.CreateSymbolicLink(directory.SecretPath, target);
                break;
        }

        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(Settings("http://127.0.0.1:1/"));
        Register(builder.Services, builder.Configuration, directory);
        using var host = builder.Build();
        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Task.Run(() => host.StartAsync()).WaitAsync(TimeSpan.FromSeconds(5)));
        StringAssert.Contains(failure.Message, "ClientSecretFile");
        Assert.IsFalse(failure.ToString().Contains(directory.Root.FullName, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task HttpClientLogsAndDiagnosticsDoNotDiscloseCredentialsOrProviderBody()
    {
        var badResponse = false;
        await using var server = await LoopbackWebApplication.StartAsync(app =>
        {
            app.MapPost("/token", () => badResponse
                ? Results.Text($"invalid response echoing {Secret} {AccessToken}", "application/json")
                : Token(AccessToken));
            app.MapPost("/ingest", () => Results.Ok());
        });
        using var directory = new TestDirectory();
        directory.WriteSecret(Secret);
        var clock = new TestClock();
        using var logs = new LogCollector();
        await using var services = BuildServices(server, directory, clock, logs);
        using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(EdgeIngestAuthentication.ClientName);
        var url = server.Urls.Single() + "/ingest";
        using var response = await client.PostAsJsonAsync(url, new { value = 1 });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        badResponse = true;
        clock.Advance(310);
        var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => client.PostAsJsonAsync(url, new { value = 1 }));
        var status = services.GetRequiredService<EdgeIngestTokenProvider>().GetDiagnostics();
        Assert.AreEqual("invalid_response", status.LastErrorCategory);
        Assert.AreEqual("unavailable", status.TokenState);
        var output = string.Join('\n', logs.Messages) + failure + status;
        foreach (var credential in new[] { Secret, AccessToken, Convert.ToBase64String(Encoding.UTF8.GetBytes("gateway:" + Secret)) })
            Assert.IsFalse(output.Contains(credential, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ApiKeyModeDoesNotCallTokenEndpoint()
    {
        await using var server = await LoopbackWebApplication.StartAsync(app => app.MapPost("/ingest", (HttpRequest request) =>
            request.Headers["X-Api-Key"] == Secret && !request.Headers.ContainsKey("Authorization")
                ? Results.Ok() : Results.Unauthorized()));
        using var directory = new TestDirectory();
        directory.WriteSecret(Secret);
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        Register(services, configuration, directory);
        await using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(EdgeIngestAuthentication.ClientName);
        using var response = await client.PostAsync(server.Urls.Single() + "/ingest", null);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("ApiKey", provider.GetRequiredService<EdgeIngestTokenProvider>().GetDiagnostics().Mode);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task IdleHostKeepsStartupCredentialUntilRestart(bool oauth)
    {
        const string rotatedSecret = "rotated-fixture-secret";
        var usedCredentials = new ConcurrentQueue<string>();
        await using var server = await LoopbackWebApplication.StartAsync(app =>
        {
            app.MapPost("/token", (HttpRequest request) =>
            {
                usedCredentials.Enqueue(request.Headers.Authorization.ToString());
                return Token(AccessToken);
            });
            app.MapPost("/ingest", (HttpRequest request) =>
            {
                if (oauth)
                    return request.Headers.Authorization == "Bearer " + AccessToken ? Results.Ok() : Results.Unauthorized();

                usedCredentials.Enqueue(request.Headers["X-Api-Key"].ToString());
                return Results.Ok();
            });
        });
        using var directory = new TestDirectory();
        directory.WriteSecret(Secret);
        var settings = Settings(server.Urls.Single());
        settings["Edge:IngestAuth:Mode"] = oauth ? "ClientCredentials" : "ApiKey";

        using (var host = CreateHost())
        {
            await host.StartAsync();
            Assert.IsEmpty(usedCredentials);
            directory.WriteSecret(rotatedSecret);
            await SendAsync(host);
            await host.StopAsync();
        }

        using var restarted = CreateHost();
        await restarted.StartAsync();
        await SendAsync(restarted);
        await restarted.StopAsync();
        CollectionAssert.AreEqual(new[] { WireValue(Secret), WireValue(rotatedSecret) }, usedCredentials.ToArray());

        string WireValue(string value) => oauth
            ? "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("gateway:" + value))
            : value;

        IHost CreateHost()
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Configuration.AddInMemoryCollection(settings);
            Register(builder.Services, builder.Configuration, directory);
            return builder.Build();
        }

        async Task SendAsync(IHost host)
        {
            using var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(EdgeIngestAuthentication.ClientName);
            using var response = await client.PostAsync(server.Urls.Single() + "/ingest", null);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [TestMethod]
    public async Task SendTimeTransportGuardRecordsSanitizedError()
    {
        using var directory = new TestDirectory();
        directory.WriteSecret(Secret);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(Settings("http://127.0.0.1:1"));
        Register(builder.Services, builder.Configuration, directory);
        builder.Services.AddHttpClient(EdgeIngestAuthentication.ClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new UnexpectedRequest());
        builder.Services.AddHttpClient(EdgeIngestAuthentication.TokenClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new UnexpectedRequest());

        using var host = builder.Build();
        await host.StartAsync();
        using var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(EdgeIngestAuthentication.ClientName);
        var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            client.PostAsync("http://fixture.invalid/ingest", null));
        var diagnostics = host.Services.GetRequiredService<EdgeIngestTokenProvider>().GetDiagnostics();
        Assert.AreEqual("insecure_ingest_endpoint", diagnostics.LastErrorCategory);
        Assert.AreEqual("unavailable", diagnostics.TokenState);
        Assert.IsFalse(failure.Message.Contains("fixture.invalid", StringComparison.Ordinal));
    }

    private sealed class UnexpectedRequest : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Transport should not have been called.");
    }

    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int MkFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    private static IResult Token(string token, int ttl = 300) =>
        Results.Json(new { token_type = "Bearer", expires_in = ttl, access_token = token });

    private static ServiceProvider BuildServices(WebApplication server, TestDirectory directory, TestClock? clock = null,
        ILoggerProvider? logs = null)
    {
        var services = new ServiceCollection();
        if (clock is not null)
            services.AddSingleton<TimeProvider>(clock);
        if (logs is not null)
            services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        Register(services, new ConfigurationBuilder().AddInMemoryCollection(Settings(server.Urls.Single())).Build(), directory);
        return services.BuildServiceProvider();
    }

    private static Dictionary<string, string?> Settings(string origin) => new()
    {
        ["Edge:IngestAuth:Mode"] = "ClientCredentials",
        ["Edge:IngestAuth:TokenEndpoint"] = new Uri(new Uri(origin), "/token").AbsoluteUri,
        ["Edge:IngestAuth:AllowInsecureTokenEndpoint"] = "true",
        ["Edge:IngestAuth:ClientId"] = "gateway",
        ["Edge:IngestAuth:ClientSecretFile"] = "credential",
        ["Edge:IngestAuth:Scopes:0"] = "ingest:weather",
        ["Edge:IngestAuth:Scopes:1"] = "ingest:power",
        ["Edge:IngestAuth:Audience"] = "api",
        ["Edge:IngestAuth:Resource"] = "urn:api"
    };

    private static void Register(IServiceCollection services, IConfiguration configuration, TestDirectory directory)
    {
        services.Configure<EdgePathOptions>(paths => paths.SecretsDirectory = directory.Root.FullName);
        services.AddHvoEdgeIngestAuthentication<EdgePathOptions>(configuration, "Test:ApiKeyFile", _ => "credential",
            _ => configuration["Edge:IngestAuth:TokenEndpoint"]);
    }

    private sealed class TestDirectory : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("edge-token-test-");
        public string SecretPath => Path.Combine(Root.FullName, "credential");
        public void WriteSecret(string value) => File.WriteAllText(SecretPath, value);
        public void Dispose() => Root.Delete(recursive: true);
    }

    private sealed class TestClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public void Advance(double seconds) => Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);
    }

    private sealed class LogCollector : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Collector(Messages);
        public void Dispose() { }

        private sealed class Collector(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception));
        }
    }
}
