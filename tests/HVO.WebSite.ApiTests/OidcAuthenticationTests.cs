using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using HVO.WebSite.v9;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace HVO.WebSite.ApiTests;

[TestClass]
public sealed class OidcAuthenticationTests
{
    private const string Issuer = "https://keycloak.example.invalid/realms/hvo-test";
    private const string Subject = "d3fbf307-e594-435d-9d08-5b31010e7256";

    [TestMethod]
    [DataRow("Admin", "operator", "Display Name", "operator", true, true)]
    [DataRow("User", null, "Display Name", "Display Name", false, true)]
    [DataRow(null, " ", null, Subject, false, false)]
    public async Task ValidatedIdTokenCreatesCookieWithExpectedRolesAndName(string? role, string? username,
        string? name, string expectedName, bool admin, bool userOrAdmin)
    {
        using var rsa = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(rsa) { KeyId = "test-signing-key" };
        string? nonce = null;
        using var factory = new IngestTrustTestFactory();
        using var configured = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                options.Configuration = new OpenIdConnectConfiguration
                {
                    Issuer = Issuer,
                    AuthorizationEndpoint = Issuer + "/protocol/openid-connect/auth",
                    SigningKeys = { signingKey }
                };
                options.Events.OnAuthorizationCodeReceived = context =>
                {
                    Assert.AreEqual("test-code", context.TokenEndpointRequest!.Code);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(context.TokenEndpointRequest.GetParameter("code_verifier")));
                    var claims = new Dictionary<string, object> { ["sub"] = Subject, ["nonce"] = nonce! };
                    if (role is not null)
                        claims["roles"] = admin ? new[] { AppRoles.Admin, AppRoles.User } : new[] { role };
                    if (username is not null)
                        claims["preferred_username"] = username;
                    if (name is not null)
                        claims["name"] = name;

                    var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                    {
                        Issuer = Issuer,
                        Audience = options.ClientId,
                        Claims = claims,
                        SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256)
                    });
                    context.HandleCodeRedemption("test-access-token", token);
                    return Task.CompletedTask;
                };
            })));
        var origin = new Uri("https://website.example.invalid");
        using var client = configured.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = origin, AllowAutoRedirect = false });
        const string destination = "/admin?view=overview";
        using var challenge = await client.GetAsync(QueryHelpers.AddQueryString("/auth/login", "returnUrl", destination));
        Assert.AreEqual(HttpStatusCode.Redirect, challenge.StatusCode);
        var protocol = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        Assert.AreEqual("code", protocol["response_type"].ToString());
        Assert.AreEqual("S256", protocol["code_challenge_method"].ToString());
        Assert.IsFalse(string.IsNullOrWhiteSpace(protocol["code_challenge"]));
        nonce = protocol["nonce"].ToString();
        using var callback = await client.PostAsync("/signin-oidc", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["code"] = "test-code", ["state"] = protocol["state"].ToString()
        }));
        Assert.AreEqual(HttpStatusCode.Redirect, callback.StatusCode, await callback.Content.ReadAsStringAsync());
        Assert.AreEqual(destination, callback.Headers.Location?.OriginalString);

        var services = configured.Services;
        var cookieScheme = services.GetRequiredService<IOptions<AuthenticationOptions>>().Value.DefaultScheme!;
        var cookie = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(cookieScheme);
        var cookieValue = callback.Headers.GetValues("Set-Cookie")
            .Single(header => header.StartsWith(cookie.Cookie.Name + "=", StringComparison.Ordinal))
            .Split(';')[0].Split('=', 2)[1];
        var ticket = cookie.TicketDataFormat.Unprotect(cookieValue)!;
        Assert.AreEqual(expectedName, ticket.Principal.Identity!.Name);
        Assert.AreEqual(Subject, ticket.Principal.FindFirstValue("sub"));
        Assert.AreEqual(admin, ticket.Principal.IsInRole(AppRoles.Admin));
        Assert.IsFalse(ticket.Properties.GetTokens().Any());

        using var scope = services.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        Assert.AreEqual(admin, (await authorization.AuthorizeAsync(ticket.Principal, "AdminOnly")).Succeeded);
        Assert.AreEqual(userOrAdmin, (await authorization.AuthorizeAsync(ticket.Principal, "UserOrAdmin")).Succeeded);
        Assert.AreEqual(userOrAdmin, (await authorization.AuthorizeAsync(ticket.Principal, "PowerStatusView")).Succeeded);
        using var adminPage = await client.GetAsync("/admin");
        Assert.AreEqual(admin ? HttpStatusCode.OK : HttpStatusCode.Redirect, adminPage.StatusCode);
        if (!admin)
            StringAssert.Contains(adminPage.Headers.Location!.OriginalString, "AccessDenied");
    }

    [TestMethod]
    [DataRow("https://outside.example.invalid")]
    [DataRow("//outside.example.invalid")]
    [DataRow("/\\outside.example.invalid")]
    [DataRow("/%5coutside.example.invalid")]
    [DataRow("/%2foutside.example.invalid")]
    [DataRow("/\t/outside.example.invalid")]
    public async Task BothAuthRoutesRejectNonLocalReturnUrl(string returnUrl)
    {
        using var factory = new IngestTrustTestFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var login = await client.GetAsync(QueryHelpers.AddQueryString("/auth/login", "returnUrl", returnUrl));
        var logoutUrl = QueryHelpers.AddQueryString("/auth/logout", "returnUrl", returnUrl);
        using var logoutPage = await client.GetAsync(logoutUrl);
        using var logoutPost = await client.PostAsync(logoutUrl, new FormUrlEncodedContent([]));
        Assert.AreEqual(HttpStatusCode.BadRequest, login.StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, logoutPage.StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, logoutPost.StatusCode);
        Assert.IsNull(login.Headers.Location);
        Assert.IsNull(logoutPage.Headers.Location);
        Assert.IsNull(logoutPost.Headers.Location);
    }

    [TestMethod]
    public async Task LogoutPostRequiresAntiforgeryToken()
    {
        using var factory = new IngestTrustTestFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.PostAsync("/auth/logout?returnUrl=%2F", new FormUrlEncodedContent([]));
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "antiforgery");
        Assert.IsNull(response.Headers.Location);
    }

    [TestMethod, DoNotParallelize]
    [DataRow("")]
    [DataRow("  ")]
    public async Task BlankKeyVaultUriStartsWithConfiguredDataProtection(string vaultUri)
    {
        const string vault = "KeyVault__Uri";
        const string applicationName = "DataProtection__ApplicationName";
        var originalVault = Environment.GetEnvironmentVariable(vault);
        var originalApplicationName = Environment.GetEnvironmentVariable(applicationName);
        try
        {
            // These settings are consumed before WebApplicationFactory adds its providers.
            Environment.SetEnvironmentVariable(vault, vaultUri);
            Environment.SetEnvironmentVariable(applicationName, "OidcHostTest");
            using var factory = new IngestTrustTestFactory();
            using var client = factory.CreateClient();
            using var response = await client.GetAsync("/health/live");
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.AreEqual("OidcHostTest", factory.Services.GetRequiredService<IOptions<DataProtectionOptions>>().Value.ApplicationDiscriminator);
        }
        finally
        {
            Environment.SetEnvironmentVariable(vault, originalVault);
            Environment.SetEnvironmentVariable(applicationName, originalApplicationName);
        }
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("directory")]
    [DataRow("blank")]
    public void InvalidSecretFileFailsActualStartupAndNeverFallsBack(string kind)
    {
        var directory = Directory.CreateTempSubdirectory("hvo-oidc-");
        try
        {
            var path = kind == "directory" ? directory.FullName : Path.Combine(directory.FullName, "redacted-file-name");
            if (kind == "blank")
                File.WriteAllText(path, " \r\n\t");
            using var factory = new IngestTrustTestFactory();
            factory.Configuration["Oidc:ClientSecretFile"] = path;
            factory.Configuration["Oidc:ClientSecret"] = "redacted-inline-value";
            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => factory.CreateClient());
            Assert.AreEqual("Oidc:ClientSecretFile must refer to a readable, non-empty regular file.", failure.Message);
            Assert.IsNull(failure.InnerException);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
