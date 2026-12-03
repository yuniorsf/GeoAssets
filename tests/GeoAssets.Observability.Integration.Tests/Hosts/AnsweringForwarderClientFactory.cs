using System.Net;
using Yarp.ReverseProxy.Forwarder;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>A gateway destination in process that answers every forwarded request 200 — for tests about the gateway's own edge, not the hop.</summary>
internal sealed class AnsweringForwarderClientFactory : IForwarderHttpClientFactory
{
    public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) => new(new Answering(), disposeHandler: true);

    private sealed class Answering : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
    }
}
