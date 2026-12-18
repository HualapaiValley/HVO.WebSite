using System.Net;
using System.Net.Http.Headers;
using HVO.Edge.Contracts;

namespace HVO.Edge.Hosting.Authentication;

internal sealed class EdgeIngestAuthenticationHandler(
    EdgeIngestAuthSnapshot options, EdgeIngestTokenProvider tokens) : DelegatingHandler
{
    private const long MaxReplayBytes = 30_000_000;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Remove(GatewayApiKeyMatcher.HeaderName);
        if (!options.UseClientCredentials)
        {
            request.Headers.Authorization = null;
            request.Headers.Add(GatewayApiKeyMatcher.HeaderName, options.Secret);
            return await base.SendAsync(request, cancellationToken);
        }

        if (request.RequestUri is not { } uri || !EdgeIngestAuthentication.AllowsBearerTransport(uri, options.AllowLoopbackHttp))
        {
            tokens.ReportDeliveryError("insecure_ingest_endpoint");
            throw new HttpRequestException("Gateway bearer delivery requires HTTPS or explicit loopback HTTP.");
        }

        // Buffer within the API's request size limit before sending so a stream can be replayed.
        if (request.Content is { } content)
            await content.LoadIntoBufferAsync(MaxReplayBytes, cancellationToken);
        var token = await tokens.GetAsync(cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            if (response.StatusCode == HttpStatusCode.Forbidden)
                tokens.ReportDeliveryError("ingest_unauthorized");
            return response;
        }

        response.Dispose();
        tokens.Reject(token);
        using var retry = await CopyAsync(request, cancellationToken);
        var replacement = await tokens.GetAsync(cancellationToken);
        retry.Headers.Authorization = new AuthenticationHeaderValue("Bearer", replacement.Value);
        response = await base.SendAsync(retry, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            tokens.Reject(replacement);
        else if (response.StatusCode == HttpStatusCode.Forbidden)
            tokens.ReportDeliveryError("ingest_unauthorized");
        response.RequestMessage = request;
        return response;
    }

    private static async Task<HttpRequestMessage> CopyAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ByteArrayContent? content = null;
        if (request.Content is { } original)
        {
            content = new ByteArrayContent(await original.ReadAsByteArrayAsync(cancellationToken));
            foreach (var header in original.Headers)
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        var copy = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy,
            Content = content
        };
        foreach (var header in request.Headers)
            if (!string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
                copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
        foreach (var option in request.Options)
            copy.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
        return copy;
    }
}
