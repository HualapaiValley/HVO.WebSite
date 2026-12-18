using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using HVO.DataModels.Data;
using HVO.DataModels.Models.V9;
using HVO.Edge.Hosting.Authentication;
using HVO.Edge.Hosting.Configuration;
using HVO.TestSupport;
using HVO.WebSite.ApiTests.SqlServer;
using HVO.WebSite.v9.Middleware;
using HVO.WebSite.v9.Models;
using HVO.WebSite.v9.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace HVO.WebSite.ApiTests;

[TestClass]
public sealed class ApiBearerAuthenticationTests
{
    private const string Audience = "hvo-observatory-api";
    private const string Source = "m2m-source";
    private const string PowerRead = "/api/v1/power/readings/recent";

    [TestMethod]
    public async Task SignedTokensUseConfiguredScopesForIngestAndReads()
    {
        await using var issuer = await TestIssuer.StartAsync();
        using var factory = issuer.CreateWebsite();
        var bmsService = new BmsAuthenticationProbe();
        using var configured = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IBmsIngestService>(bmsService))));
        using var client = configured.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var serviceScope = configured.Services.CreateScope();
        var legacy = serviceScope.ServiceProvider.GetRequiredService<HvoDbContext>();
        legacy.DavisVantageProConsoleRecordsNews.Add(new() { RecordDateTime = DateTime.UtcNow });
        await legacy.SaveChangesAsync();

        var token = issuer.Sign(new Dictionary<string, object>
        {
            ["scope"] = new[] { "ingest:weather ingest:power", "read:weather" },
            ["scp"] = new[] { "ingest:bms", "read:power" },
            ["source"] = new[] { Source, "another-source" }
        });
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        foreach (var route in IngestTrustBoundaryTests.Routes)
        {
            using var response = await client.PostAsJsonAsync("/api/v1/" + route,
                IngestTrustBoundaryTests.Payload(route, Source, "davis"));
            Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, route + " " + await response.Content.ReadAsStringAsync());
        }

        using var bms = await client.PostAsJsonAsync("/api/v1/bms/readings", BmsPayload());
        Assert.AreEqual(HttpStatusCode.Created, bms.StatusCode);
        Assert.AreEqual(1, bmsService.Received);

        foreach (var route in new[] { PowerRead, "/api/v1/weather/latest" })
        {
            using var response = await client.GetAsync(route);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, route);
        }

        client.DefaultRequestHeaders.Authorization = new("Bearer", issuer.Sign(new() { ["scope"] = "read:api" }));
        using var read = await client.GetAsync(PowerRead);
        Assert.AreEqual(HttpStatusCode.OK, read.StatusCode);
    }

    [TestMethod, TestCategory("Integration"), TestCategory("SqlServerIntegration")]
    public async Task BmsIngestWithJwtPersistsInDisposableSqlServer()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        await using var issuer = await TestIssuer.StartAsync();
        using var factory = issuer.CreateWebsite(() => database.CreateContext());
        using var client = CreateClient(factory);
        client.DefaultRequestHeaders.Authorization = new("Bearer", issuer.Sign(new() { ["scope"] = "ingest:bms" }));
        using var response = await client.PostAsJsonAsync("/api/v1/bms/readings", BmsPayload());
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
        await using var db = database.CreateContext();
        Assert.AreEqual(1, await db.BmsReadings.CountAsync());
    }

    [TestMethod]
    [DataRow("absent", HttpStatusCode.Forbidden)]
    [DataRow("wrong-scope", HttpStatusCode.Forbidden)]
    [DataRow("scope-substring", HttpStatusCode.Forbidden)]
    [DataRow("expired", HttpStatusCode.Unauthorized)]
    [DataRow("bad-signature", HttpStatusCode.Unauthorized)]
    [DataRow("wrong-issuer", HttpStatusCode.Unauthorized)]
    [DataRow("wrong-audience", HttpStatusCode.Unauthorized)]
    [DataRow("unsigned", HttpStatusCode.Unauthorized)]
    [DataRow("missing", HttpStatusCode.Unauthorized)]
    public async Task ApiRejectionsDoNotRedirect(string scenario, HttpStatusCode expected)
    {
        await using var issuer = await TestIssuer.StartAsync();
        using var factory = issuer.CreateWebsite();
        using var client = CreateClient(factory);
        using var otherKey = RSA.Create(2048);
        var claims = new Dictionary<string, object>();
        if (scenario != "absent")
            claims["scope"] = scenario switch { "wrong-scope" => "read:weather", "scope-substring" => "prefixread:power", _ => "read:power" };
        if (scenario != "missing")
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", issuer.Sign(claims,
                issuer: scenario == "wrong-issuer" ? issuer.Origin + "/other" : null,
                audience: scenario == "wrong-audience" ? "wrong" : Audience,
                expired: scenario == "expired",
                unsigned: scenario == "unsigned",
                alternateKey: scenario == "bad-signature" ? otherKey : null));
        }

        using var response = await client.GetAsync(PowerRead);
        Assert.AreEqual(expected, response.StatusCode);
        Assert.IsNull(response.Headers.Location);
    }

    [TestMethod]
    public async Task PublicWeatherAllowsAnonymousTrafficAndRejectsAnInvalidPresentedCredential()
    {
        using var factory = new IngestTrustTestFactory();
        using var client = CreateClient(factory);
        foreach (var route in new[] { "/api/v1/weather/current", "/api/v1/weather/highs-lows" })
        {
            using var anonymous = await client.GetAsync(route);
            Assert.AreEqual(HttpStatusCode.NotFound, anonymous.StatusCode, "The fixture has no weather observations.");
            using var request = new HttpRequestMessage(HttpMethod.Get, route);
            request.Headers.Authorization = new("Bearer", "invalid-credential");
            using var invalid = await client.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.Unauthorized, invalid.StatusCode);
            Assert.IsNull(invalid.Headers.Location);
        }
        using var live = await client.GetAsync("/health/live");
        Assert.AreEqual(HttpStatusCode.OK, live.StatusCode);
    }

    [TestMethod]
    public async Task CookieAndApiCredentialsCannotCrossAuthenticationBoundary()
    {
        await using var issuer = await TestIssuer.StartAsync();
        using var factory = issuer.CreateWebsite();
        using var client = CreateClient(factory);
        var cookieScheme = factory.Services.GetRequiredService<IOptions<AuthenticationOptions>>().Value.DefaultScheme!;
        var cookies = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(cookieScheme);
        var identity = new ClaimsIdentity([new Claim("scope", "read:power")], cookieScheme);
        var ticket = cookies.TicketDataFormat.Protect(new AuthenticationTicket(new ClaimsPrincipal(identity),
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, cookieScheme));
        using var cookieRequest = new HttpRequestMessage(HttpMethod.Get, PowerRead);
        cookieRequest.Headers.Add("Cookie", $"{cookies.Cookie.Name}={ticket}");
        using var apiResponse = await client.SendAsync(cookieRequest);
        Assert.AreEqual(HttpStatusCode.Unauthorized, apiResponse.StatusCode);
        Assert.IsNull(apiResponse.Headers.Location);

        using var browser = new HttpRequestMessage(HttpMethod.Get, "/admin");
        browser.Headers.Authorization = new("Bearer", issuer.Sign(new() { ["roles"] = "Admin", ["scope"] = "read:power" }));
        // Existing OIDC uses a separate discovery provider. Exercise its local-only challenge.
        using var browserFactory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.Configure<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>(Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectDefaults.AuthenticationScheme,
                options => options.Configuration = new() { AuthorizationEndpoint = issuer.Origin + "/interactive-auth" })));
        using var browserClient = browserFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var browserResponse = await browserClient.SendAsync(browser);
        Assert.AreEqual(HttpStatusCode.Redirect, browserResponse.StatusCode);
    }

    [TestMethod]
    [DataRow(false, true, HttpStatusCode.Forbidden)]
    [DataRow(true, false, HttpStatusCode.Forbidden)]
    [DataRow(true, true, HttpStatusCode.Created)]
    public async Task JwtNeedsServerBindingAndExactSourceForLegacyReservation(bool bound, bool exactSource, HttpStatusCode expected)
    {
        await using var issuer = await TestIssuer.StartAsync();
        using var factory = issuer.CreateWebsite();
        var reservedId = Guid.Parse("7f22801f-2a7c-4de4-b078-e3395b07520c");
        if (bound)
            factory.Configuration["ApiBearer:LegacySourceOwners:service-account-gateway"] = reservedId.ToString();
        using var client = CreateClient(factory);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HvoV9DbContext>();
        var legacyOwner = new ApiKey { Id = reservedId, Name = "existing-owner", IsActive = true,
            KeyHash = ApiKeyAuthMiddleware.HashKey("static-test-key") };
        legacyOwner.Claims.Add(new() { ClaimType = "scope", ClaimValue = "ingest:power" });
        legacyOwner.Claims.Add(new() { ClaimType = "source", ClaimValue = "govee:matrix" });
        db.ApiKeys.Add(legacyOwner);
        await db.SaveChangesAsync();
        client.DefaultRequestHeaders.Authorization = new("Bearer", issuer.Sign(new()
        {
            ["scope"] = "ingest:power",
            ["source"] = exactSource ? "govee:matrix" : "GOVEE:matrix",
            ["api_key_id"] = reservedId.ToString(),
            ["HVO:LEGACY-SOURCE-OWNER"] = reservedId.ToString()
        }));
        using var response = await client.PostAsJsonAsync("/api/v1/power/smartshunt-observations/batch",
            IngestTrustBoundaryTests.Payload("power/smartshunt-observations/batch", "govee:matrix", "victron-smartshunt"));
        Assert.AreEqual(expected, response.StatusCode);

        client.DefaultRequestHeaders.Authorization = null;
        client.DefaultRequestHeaders.Add("X-Api-Key", "static-test-key");
        using var fallback = await client.PostAsJsonAsync("/api/v1/power/smartshunt-observations/batch",
            IngestTrustBoundaryTests.Payload("power/smartshunt-observations/batch", "govee:matrix", "victron-smartshunt"));
        Assert.AreEqual(HttpStatusCode.Created, fallback.StatusCode);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task StaticKeysWorkUsingBothHeadersAndHonorOwnerStatus(bool user, bool bearer)
    {
        using var factory = new IngestTrustTestFactory();
        using var client = CreateClient(factory);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HvoV9DbContext>();
        var owner = new ApiKeyOwner { Id = Guid.NewGuid(), SubjectId = "user-subject" };
        var plaintext = bearer ? "hvo_test-key" : "legacy-test-key";
        var key = new ApiKey
        {
            Id = Guid.NewGuid(), Name = "test", KeyHash = ApiKeyAuthMiddleware.HashKey(plaintext), IsActive = true,
            Type = user ? ApiKeyType.User : ApiKeyType.System, Owner = user ? owner : null
        };
        key.Claims.Add(new() { ClaimType = "scope", ClaimValue = "read:power" });
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync();

        if (bearer) client.DefaultRequestHeaders.Authorization = new("Bearer", plaintext);
        else client.DefaultRequestHeaders.Add("X-Api-Key", plaintext);
        using var response = await client.GetAsync(PowerRead);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        if (user)
        {
            owner.IsEnabled = false;
            await db.SaveChangesAsync();
            using var rejected = await client.GetAsync(PowerRead);
            Assert.AreEqual(HttpStatusCode.Unauthorized, rejected.StatusCode);
            Assert.IsNull(rejected.Headers.Location);
        }
    }

    [TestMethod]
    [DataRow("Authority", "http://127.0.0.1/realm")]
    [DataRow("Authority", "https://user:password@issuer.invalid")]
    [DataRow("ValidAudience", "")]
    [DataRow("ValidAudience", "hvo-website-test")]
    [DataRow("MetadataAddress", "file:///discovery")]
    public void BadConfigurationFailsDuringHostStartup(string key, string value)
    {
        using var factory = new IngestTrustTestFactory();
        factory.Configuration["ApiBearer:Enabled"] = "true";
        factory.Configuration["ApiBearer:Authority"] = "https://issuer.invalid";
        factory.Configuration["ApiBearer:ValidAudience"] = Audience;
        factory.Configuration["ApiBearer:" + key] = value;
        var failure = Assert.ThrowsExactly<InvalidOperationException>(() => factory.CreateClient());
        StringAssert.Contains(failure.Message, "ApiBearer");
    }

    [TestMethod]
    [DataRow("service-account-bad", "raw-malformed-value", false)]
    [DataRow("service-account-bad", "raw-malformed-value", true)]
    [DataRow("service-account-bad", " ", false)]
    [DataRow("service-account-bad", "00000000-0000-0000-0000-000000000000", false)]
    [DataRow(" ", "7f22801f-2a7c-4de4-b078-e3395b07520c", false)]
    public void InvalidLegacySourceBindingFailsStartupWithoutEchoingValue(string subject, string value, bool includeValid)
    {
        using var factory = new IngestTrustTestFactory();
        factory.Configuration["ApiBearer:Enabled"] = "true";
        factory.Configuration["ApiBearer:Authority"] = "https://fixture.invalid";
        factory.Configuration["ApiBearer:ValidAudience"] = Audience;
        factory.Configuration["ApiBearer:LegacySourceOwners:" + subject] = value;
        if (includeValid)
            factory.Configuration["ApiBearer:LegacySourceOwners:valid-subject"] = "7f22801f-2a7c-4de4-b078-e3395b07520c";

        var failure = Assert.ThrowsExactly<InvalidOperationException>(() => factory.CreateClient());
        StringAssert.Contains(failure.Message, "ApiBearer:LegacySourceOwners");
        if (!string.IsNullOrWhiteSpace(value))
            Assert.IsFalse(failure.ToString().Contains(value, StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public async Task ArrayOnlyAudienceAcceptsJwtWithBlankComposePlaceholder(string placeholder)
    {
        await using var issuer = await TestIssuer.StartAsync();
        using var factory = issuer.CreateWebsite();
        factory.Configuration["ApiBearer:ValidAudience"] = placeholder;
        using var client = CreateClient(factory);
        client.DefaultRequestHeaders.Authorization = new("Bearer", issuer.Sign(new() { ["scope"] = "read:power" }));
        using var response = await client.GetAsync(PowerRead);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("  ")]
    [DataRow("hvo-website-test")]
    public void InvalidArrayAudienceFailsDuringHostStartup(string invalidAudience)
    {
        using var factory = new IngestTrustTestFactory();
        factory.Configuration["ApiBearer:Enabled"] = "true";
        factory.Configuration["ApiBearer:Authority"] = "https://fixture.invalid";
        factory.Configuration["ApiBearer:ValidAudience"] = "";
        factory.Configuration["ApiBearer:ValidAudiences:0"] = Audience;
        factory.Configuration["ApiBearer:ValidAudiences:1"] = invalidAudience;
        var failure = Assert.ThrowsExactly<InvalidOperationException>(() => factory.CreateClient());
        StringAssert.Contains(failure.Message, "ApiBearer");
    }

    [TestMethod]
    public async Task EdgeClientFetchesRsaJwtAndPostsToWebsiteOverLoopback()
    {
        await using var issuer = await TestIssuer.StartAsync();
        using var factory = issuer.CreateWebsite();
        factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        factory.StartServer();
        var website = new Uri(factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        var directory = Directory.CreateTempSubdirectory("m2m-website-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "oauth"), TestIssuer.Secret);
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Edge:IngestAuth:Mode"] = "ClientCredentials",
                ["Edge:IngestAuth:TokenEndpoint"] = issuer.Origin + "/token",
                ["Edge:IngestAuth:AllowInsecureTokenEndpoint"] = "true",
                ["Edge:IngestAuth:ClientId"] = "gateway",
                ["Edge:IngestAuth:ClientSecretFile"] = "oauth",
                ["Edge:IngestAuth:Scopes:0"] = "ingest:weather"
            }).Build();
            var services = new ServiceCollection();
            services.Configure<EdgePathOptions>(paths => paths.SecretsDirectory = directory.FullName);
            services.AddHvoEdgeIngestAuthentication<EdgePathOptions>(configuration, "unused", _ => "unused", _ => website.AbsoluteUri);
            await using var provider = services.BuildServiceProvider();
            using var gateway = provider.GetRequiredService<IHttpClientFactory>().CreateClient(EdgeIngestAuthentication.ClientName);
            using var response = await gateway.PostAsJsonAsync(new Uri(website, "/api/v1/weather/raw"),
                IngestTrustBoundaryTests.Payload("weather/raw", Source, "davis"));
            Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
            Assert.AreEqual(1, issuer.TokenRequests);
            using var scope = factory.Services.CreateScope();
            Assert.AreEqual(1, await scope.ServiceProvider.GetRequiredService<HvoV9DbContext>().WeatherRaw.CountAsync());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static HttpClient CreateClient(IngestTrustTestFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static object BmsPayload() => new[]
    {
        new { reading = new { deviceAddress = "AA:BB:CC:DD:EE:FF", deviceAlias = "Test BMS", recordedAtUtc = DateTime.UtcNow } }
    };

    private sealed class BmsAuthenticationProbe : IBmsIngestService
    {
        public int Received { get; private set; }

        public Task<BmsIngestBatchResponse> IngestReadingsAsync(IReadOnlyList<BmsIngestRequest> requests, CancellationToken ct)
        {
            Received = requests.Count;
            return Task.FromResult(new BmsIngestBatchResponse { Inserted = requests.Count, Failed = [] });
        }
    }

    private sealed class TestIssuer : IAsyncDisposable
    {
        public const string Secret = "disposable-issuer-secret";
        private readonly RSA _rsa = RSA.Create(2048);
        private WebApplication _app = null!;
        private int _tokenRequests;
        public int TokenRequests => _tokenRequests;
        public string Origin => _app.Urls.Single();
        private string Realm => Origin + "/realms/observatory";

        public static async Task<TestIssuer> StartAsync()
        {
            var issuer = new TestIssuer();
            var parameters = issuer._rsa.ExportParameters(false);
            issuer._app = await LoopbackWebApplication.StartAsync(app =>
            {
                app.MapGet("/discovery", () => Results.Json(new { issuer = issuer.Realm, jwks_uri = issuer.Origin + "/jwks" }));
                app.MapGet("/jwks", () => Results.Json(new
                {
                    keys = new[] { new { kty = "RSA", kid = "loopback", alg = "RS256", use = "sig",
                        n = Base64UrlEncoder.Encode(parameters.Modulus!), e = Base64UrlEncoder.Encode(parameters.Exponent!) } }
                }));
                app.MapPost("/token", async (HttpRequest request) =>
                {
                    Interlocked.Increment(ref issuer._tokenRequests);
                    var form = await request.ReadFormAsync();
                    var basic = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("gateway:" + Secret));
                    if (request.Headers.Authorization != "Basic " + basic
                        || form["grant_type"] != "client_credentials" || form["scope"] != "ingest:weather")
                        return Results.Unauthorized();
                    return Results.Json(new
                    {
                        access_token = issuer.Sign(new() { ["scope"] = "ingest:weather" }),
                        expires_in = 300, token_type = "Bearer"
                    });
                });
            });
            return issuer;
        }

        public IngestTrustTestFactory CreateWebsite(Func<HvoV9DbContext>? contextFactory = null)
        {
            var factory = new IngestTrustTestFactory { ContextFactory = contextFactory };
            factory.Configuration["ApiBearer:Enabled"] = "true";
            factory.Configuration["ApiBearer:Authority"] = Realm;
            factory.Configuration["ApiBearer:MetadataAddress"] = Origin + "/discovery";
            factory.Configuration["ApiBearer:ValidAudiences:0"] = Audience;
            factory.Configuration["ApiBearer:RequireHttpsMetadata"] = "false";
            return factory;
        }

        public string Sign(Dictionary<string, object> claims, string? issuer = null, string audience = Audience,
            bool expired = false, bool unsigned = false, RSA? alternateKey = null)
        {
            claims["sub"] = "service-account-gateway";
            var now = DateTime.UtcNow;
            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = issuer ?? Realm,
                Audience = audience,
                Claims = claims,
                IssuedAt = now.AddMinutes(-10),
                NotBefore = now.AddMinutes(-10),
                Expires = expired ? now.AddSeconds(-1) : now.AddMinutes(5),
                SigningCredentials = unsigned ? null : new(new RsaSecurityKey(alternateKey ?? _rsa) { KeyId = "loopback" },
                    SecurityAlgorithms.RsaSha256)
            });
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            _rsa.Dispose();
        }
    }
}
