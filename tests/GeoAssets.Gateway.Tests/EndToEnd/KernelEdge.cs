using System.Net;
using System.Text;

namespace GeoAssets.Gateway.Tests.EndToEnd;

/// <summary>
/// The kernel as the gateway sees it: it answers the order-type registry (<c>GET /api/registry/order-types</c>, with
/// <paramref name="descriptorsJson"/>) and every other request with nothing (404) — the kernel does not host the vertical.
/// </summary>
internal sealed class KernelEdge(string descriptorsJson) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Get && string.Equals(request.RequestUri!.AbsolutePath, "/api/registry/order-types", StringComparison.Ordinal))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(descriptorsJson, Encoding.UTF8, "application/json") });
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
