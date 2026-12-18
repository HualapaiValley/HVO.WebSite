using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HVO.Edge.Contracts;
using Microsoft.Extensions.Options;

namespace HVO.Edge.Hosting.Authentication;

internal sealed class EdgeIngestTokenProvider(
    IHttpClientFactory clients, IOptions<EdgeIngestAuthOptions> configured, TimeProvider clock) : IDisposable
{
    private readonly SemaphoreSlim _refresh = new(1);
    private CachedToken? _cached;
    private string? _lastError;

    public async Task<CachedToken> GetAsync(CancellationToken cancellationToken)
    {
        var cached = ReadFreshToken();
        if (cached is not null)
            return cached;

        await _refresh.WaitAsync(cancellationToken);
        try
        {
            cached = ReadFreshToken();
            if (cached is not null)
                return cached;

            var token = await FetchAsync(configured.Value, cancellationToken);
            Volatile.Write(ref _lastError, null);
            Volatile.Write(ref _cached, token);
            return token;
        }
        finally
        {
            _refresh.Release();
        }
    }

    public void Reject(CachedToken token)
    {
        // A late response for an old token cannot invalidate its replacement.
        if (ReferenceEquals(Interlocked.CompareExchange(ref _cached, null, token), token))
            Volatile.Write(ref _lastError, "ingest_unauthorized");
    }

    public GatewayIngestAuthDiagnostics GetDiagnostics()
    {
        if (!configured.Value.UseClientCredentials)
            return new("ApiKey", null, null);

        var cached = Volatile.Read(ref _cached);
        var error = Volatile.Read(ref _lastError);
        var state = cached is not null && clock.GetElapsedTime(cached.AcquiredAt) < cached.Lifetime
            ? "usable" : error is null ? "awaiting_token" : "unavailable";
        return new("ClientCredentials", state, error);
    }

    private CachedToken? ReadFreshToken()
    {
        var cached = Volatile.Read(ref _cached);
        return cached is not null && clock.GetElapsedTime(cached.AcquiredAt) < cached.RefreshAfter ? cached : null;
    }

    private async Task<CachedToken> FetchAsync(EdgeIngestAuthOptions options, CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string> { ["grant_type"] = "client_credentials" };
        if (options.Scopes.Length > 0)
            form["scope"] = string.Join(' ', options.Scopes);
        if (!string.IsNullOrWhiteSpace(options.Audience))
            form["audience"] = options.Audience;
        if (!string.IsNullOrWhiteSpace(options.Resource))
            form["resource"] = options.Resource;

        using var request = new HttpRequestMessage(HttpMethod.Post, options.TokenEndpoint);
        request.Content = new FormUrlEncodedContent(form);
        var basic = WebUtility.UrlEncode(options.ClientId) + ":" + WebUtility.UrlEncode(options.Secret);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(basic)));

        using var client = clients.CreateClient(EdgeIngestAuthentication.TokenClientName);
        var start = clock.GetTimestamp();
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failure("endpoint_timeout");
        }
        catch (HttpRequestException)
        {
            throw Failure("endpoint_transport");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw Failure("endpoint_rejected");

            TokenResponse? payload;
            try
            {
                payload = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or NotSupportedException)
            {
                throw Failure("invalid_response");
            }

            if (payload is null || payload.ExpiresIn <= 0
                || !string.Equals(payload.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrEmpty(payload.AccessToken)
                || payload.AccessToken.Any(c => !(char.IsAsciiLetterOrDigit(c) || "-._~+/=".Contains(c))))
                throw Failure("invalid_response");

            var lifetime = TimeSpan.FromSeconds(payload.ExpiresIn);
            if (clock.GetElapsedTime(start) >= lifetime)
                throw Failure("expired_response");

            // Use a fraction of short lifetimes, capped at 60 seconds for longer tokens.
            var skew = TimeSpan.FromTicks(Math.Min(TimeSpan.FromSeconds(60).Ticks, lifetime.Ticks / 10));
            return new CachedToken(payload.AccessToken, start, lifetime, lifetime - skew);
        }
    }

    private HttpRequestException Failure(string category)
    {
        Volatile.Write(ref _lastError, category);
        return new HttpRequestException($"Gateway token acquisition failed ({category}).");
    }

    public void Dispose() => _refresh.Dispose();

    internal sealed class CachedToken(string value, long acquiredAt, TimeSpan lifetime, TimeSpan refreshAfter)
    {
        public string Value { get; } = value;
        public long AcquiredAt { get; } = acquiredAt;
        public TimeSpan Lifetime { get; } = lifetime;
        public TimeSpan RefreshAfter { get; } = refreshAfter;
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")] public string? AccessToken { get; init; }
        [JsonPropertyName("token_type")] public string? TokenType { get; init; }
        [JsonPropertyName("expires_in")] public int ExpiresIn { get; init; }
    }
}
