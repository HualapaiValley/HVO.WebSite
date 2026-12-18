using System.Text;
using HVO.Edge.Hosting.Configuration;
using HVO.Edge.Outbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HVO.TestSupport;

internal static class GatewayOutboxAuthenticationTest
{
    public static async Task VerifyAsync<TOptions>(bool oauth, string route, EdgeOutboxRecord record,
        Action<HostApplicationBuilder> register, Func<Uri, TOptions> options) where TOptions : class
    {
        const string clientSecret = "loopback-client-secret";
        const string accessToken = "loopback-access-token";
        const string apiKey = "loopback-api-key";
        var basic = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("loopback-client:" + clientSecret));
        var tokenRequests = 0;
        var ingestRequests = 0;
        await using var server = await LoopbackWebApplication.StartAsync(app =>
        {
            app.MapPost("/token", async (HttpRequest request) =>
            {
                Interlocked.Increment(ref tokenRequests);
                var form = await request.ReadFormAsync();
                if (request.Headers.Authorization != basic || form["grant_type"] != "client_credentials")
                    return Results.Unauthorized();
                return Results.Json(new { access_token = accessToken, token_type = "Bearer", expires_in = 300 });
            });
            app.MapPost(route, (HttpRequest request) =>
            {
                Interlocked.Increment(ref ingestRequests);
                var valid = oauth
                    ? request.Headers.Authorization == "Bearer " + accessToken && !request.Headers.ContainsKey("X-Api-Key")
                    : request.Headers["X-Api-Key"] == apiKey && !request.Headers.ContainsKey("Authorization");
                return valid
                    ? Results.Json(new { inserted = 1, skipped = 0, failed = Array.Empty<object>() }, statusCode: 201)
                    : Results.Unauthorized();
            });
        });

        var origin = new Uri(server.Urls.Single());
        var secrets = Directory.CreateTempSubdirectory("gateway-auth-");
        try
        {
            // Only the configured mode's file is present.
            await File.WriteAllTextAsync(Path.Combine(secrets.FullName, oauth ? "oauth-secret" : "central-ingest-api-key"),
                oauth ? clientSecret : apiKey);
            var builder = Host.CreateApplicationBuilder();
            if (oauth)
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Edge:IngestAuth:Mode"] = "ClientCredentials",
                    ["Edge:IngestAuth:TokenEndpoint"] = new Uri(origin, "/token").AbsoluteUri,
                    ["Edge:IngestAuth:AllowInsecureTokenEndpoint"] = "true",
                    ["Edge:IngestAuth:ClientId"] = "loopback-client",
                    ["Edge:IngestAuth:ClientSecretFile"] = "oauth-secret"
                });
            }

            register(builder);
            builder.Services.Configure<EdgePathOptions>(setting => setting.SecretsDirectory = secrets.FullName);
            builder.Services.AddSingleton(Options.Create(options(origin)));
            // Resolve the real registered sender without starting hardware workers.
            await using var services = builder.Services.BuildServiceProvider();
            var sender = services.GetRequiredService<IEdgeOutboxBatchSender>();
            var outcomes = await sender.SendAsync([record], CancellationToken.None);
            Assert.AreEqual(EdgeOutboxSendStatus.Sent, outcomes.Single().Status);
            Assert.AreEqual(1, ingestRequests);
            Assert.AreEqual(oauth ? 1 : 0, tokenRequests);
        }
        finally
        {
            secrets.Delete(recursive: true);
        }
    }
}
