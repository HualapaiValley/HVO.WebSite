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
        this IServiceCollection services, IConfiguration configuration, string apiKeyFileSetting,
        Func<TOptions, string> getApiKeyFile, Func<TOptions, string?> getIngestEndpoint)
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
                options.Snapshot = new(options, secrets.ReadRequired(getApiKeyFile(legacy.Value), apiKeyFileSetting));
                return;
            }

            if (!options.Mode.Equals("ClientCredentials", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Edge:IngestAuth:Mode must be ApiKey or ClientCredentials.");
            if (!Uri.TryCreate(options.TokenEndpoint, UriKind.Absolute, out var endpoint)
                || !endpoint.IsWellFormedOriginalString()
                || !AllowsBearerTransport(endpoint, options.AllowInsecureTokenEndpoint)
                || endpoint.UserInfo.Length > 0 || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0)
                throw new InvalidOperationException("Edge:IngestAuth:TokenEndpoint requires HTTPS or explicit loopback HTTP.");
            if (!Uri.TryCreate(getIngestEndpoint(legacy.Value), UriKind.Absolute, out var ingestEndpoint)
                || !AllowsBearerTransport(ingestEndpoint, options.AllowInsecureTokenEndpoint))
                throw new InvalidOperationException("The central ingest endpoint requires HTTPS or explicit loopback HTTP in ClientCredentials mode (Edge:IngestAuth:AllowInsecureTokenEndpoint).");
            if (string.IsNullOrWhiteSpace(options.ClientId))
                throw new InvalidOperationException("Edge:IngestAuth:ClientId is required.");
            if (options.TimeoutSeconds is < 1 or > 60)
                throw new InvalidOperationException("Edge:IngestAuth:TimeoutSeconds must be between 1 and 60.");
            if (options.Scopes.Any(scope => string.IsNullOrWhiteSpace(scope) || scope.Any(char.IsWhiteSpace)))
                throw new InvalidOperationException("Edge:IngestAuth:Scopes entries must be individual scope names.");

            options.Snapshot = new(options, secrets.ReadRequired(options.ClientSecretFile, section + ":ClientSecretFile"), endpoint);
        }).ValidateOnStart();

        // ValidateOnStart initializes this same monitor entry. All consumers use
        // the immutable snapshot, so first use does not configure options again.
        services.TryAddSingleton(provider => provider.GetRequiredService<IOptionsMonitor<EdgeIngestAuthOptions>>().CurrentValue.Snapshot);
        services.TryAddSingleton<EdgeIngestTokenProvider>();
        services.AddTransient<EdgeIngestAuthenticationHandler>();
        services.AddHttpClient(TokenClientName, (provider, client) =>
        {
            client.Timeout = provider.GetRequiredService<EdgeIngestAuthSnapshot>().Timeout;
            client.MaxResponseContentBufferSize = 64 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(CreateTransport).RemoveAllLoggers();

        services.AddHttpClient(ClientName)
            .ConfigurePrimaryHttpMessageHandler(CreateTransport)
            .RemoveAllLoggers()
            .AddHttpMessageHandler<EdgeIngestAuthenticationHandler>()
            .AddStandardResilienceHandler();
        return services;
    }

    internal static bool AllowsBearerTransport(Uri endpoint, bool allowLoopbackHttp) =>
        endpoint.IsAbsoluteUri && (endpoint.Scheme == Uri.UriSchemeHttps
            || allowLoopbackHttp && endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback);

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

    internal EdgeIngestAuthSnapshot Snapshot { get; set; } = null!;
}

internal sealed class EdgeIngestAuthSnapshot(EdgeIngestAuthOptions options, string secret, Uri? tokenEndpoint = null)
{
    public bool UseClientCredentials => TokenEndpoint is not null;
    public Uri? TokenEndpoint { get; } = tokenEndpoint;
    public bool AllowLoopbackHttp { get; } = options.AllowInsecureTokenEndpoint;
    public string ClientId { get; } = options.ClientId;
    public string Secret { get; } = secret;
    public string Scope { get; } = string.Join(' ', options.Scopes);
    public string? Audience { get; } = options.Audience;
    public string? Resource { get; } = options.Resource;
    public TimeSpan Timeout { get; } = TimeSpan.FromSeconds(options.TimeoutSeconds);
}
