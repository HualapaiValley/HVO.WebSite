using HVO.Edge.Hosting.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace HVO.Edge.Hosting.Authentication;

public static class EdgeIngestAuthentication
{
    public const string ClientName = "HvoEdgeIngest";
    internal const string TokenClientName = "HvoEdgeIngestToken";

    public static IServiceCollection AddHvoEdgeIngestAuthentication<TOptions>(
        this IServiceCollection services, IConfiguration configuration, string apiKeyFileSetting, Func<TOptions, string> getApiKeyFile)
        where TOptions : class
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<SecretFileResolver>();
        services.AddOptions<EdgeIngestAuthOptions>().Configure<SecretFileResolver, IOptions<TOptions>>((options, secrets, legacy) =>
        {
            const string section = "Edge:IngestAuth";
            try
            {
                configuration.GetSection(section).Bind(options);
            }
            catch (InvalidOperationException)
            {
                throw new InvalidOperationException("Edge:IngestAuth settings contain an invalid value.");
            }

            if (options.Mode.Equals("ApiKey", StringComparison.OrdinalIgnoreCase))
            {
                options.Secret = secrets.ReadRequired(getApiKeyFile(legacy.Value), apiKeyFileSetting);
                return;
            }

            if (!options.Mode.Equals("ClientCredentials", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Edge:IngestAuth:Mode must be ApiKey or ClientCredentials.");
            if (!Uri.TryCreate(options.TokenEndpoint, UriKind.Absolute, out var endpoint)
                || !endpoint.IsWellFormedOriginalString()
                || !(endpoint.Scheme == Uri.UriSchemeHttps
                    || options.AllowInsecureTokenEndpoint && endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback)
                || endpoint.UserInfo.Length > 0 || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0)
                throw new InvalidOperationException("Edge:IngestAuth:TokenEndpoint requires HTTPS or explicit loopback HTTP.");
            if (string.IsNullOrWhiteSpace(options.ClientId))
                throw new InvalidOperationException("Edge:IngestAuth:ClientId is required.");
            if (options.TimeoutSeconds is < 1 or > 60)
                throw new InvalidOperationException("Edge:IngestAuth:TimeoutSeconds must be between 1 and 60.");
            if (options.Scopes.Any(scope => string.IsNullOrWhiteSpace(scope) || scope.Any(char.IsWhiteSpace)))
                throw new InvalidOperationException("Edge:IngestAuth:Scopes entries must be individual scope names.");

            options.UseClientCredentials = true;
            options.Secret = secrets.ReadRequired(options.ClientSecretFile, section + ":ClientSecretFile");
        }).ValidateOnStart();

        services.TryAddSingleton<EdgeIngestTokenProvider>();
        services.AddTransient<EdgeIngestAuthenticationHandler>();
        services.AddHttpClient(TokenClientName, (provider, client) =>
        {
            client.Timeout = TimeSpan.FromSeconds(provider.GetRequiredService<IOptions<EdgeIngestAuthOptions>>().Value.TimeoutSeconds);
            client.MaxResponseContentBufferSize = 64 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(CreateTransport).RemoveAllLoggers();

        services.AddHttpClient(ClientName)
            .ConfigurePrimaryHttpMessageHandler(CreateTransport)
            .RemoveAllLoggers()
            .AddHttpMessageHandler<EdgeIngestAuthenticationHandler>()
            .AddStandardResilienceHandler();
        return services;
    }

    private static SocketsHttpHandler CreateTransport() => new() { AllowAutoRedirect = false, UseCookies = false };
}

internal sealed class EdgeIngestAuthOptions
{
    public string Mode { get; set; } = "ApiKey";
    public string TokenEndpoint { get; set; } = "";
    public bool AllowInsecureTokenEndpoint { get; set; }
    public string ClientId { get; set; } = "";
    public string ClientSecretFile { get; set; } = "";
    public string[] Scopes { get; set; } = [];
    public string? Audience { get; set; }
    public string? Resource { get; set; }
    public int TimeoutSeconds { get; set; } = 10;

    internal bool UseClientCredentials { get; set; }
    internal string Secret { get; set; } = "";
}
