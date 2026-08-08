namespace TestTracking.Tfs;

/// <summary>Guards the adapter from accidentally mutating an Azure DevOps instance.</summary>
public sealed class ReadOnlyRequestPolicy
{
    public void EnsureAllowed(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureAllowed(request.Method, request.RequestUri);
    }

    public void EnsureAllowed(HttpMethod method, Uri? requestUri)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(requestUri);

        if (method == HttpMethod.Get || method == HttpMethod.Head)
        {
            return;
        }

        if (method == HttpMethod.Post && IsOfficialReadQuery(requestUri))
        {
            return;
        }

        throw new InvalidOperationException(
            $"The read-only TFS adapter refuses {method.Method} requests outside official read query endpoints.");
    }

    public async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        Uri requestUri,
        HttpContent? content,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, requestUri) { Content = content };
        EnsureAllowed(request);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
    }

    private static bool IsOfficialReadQuery(Uri requestUri)
    {
        var path = requestUri.AbsolutePath.TrimEnd('/');
        return path.EndsWith("/_apis/wit/wiql", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith("/_apis/wit/workitemsbatch", StringComparison.OrdinalIgnoreCase);
    }
}
