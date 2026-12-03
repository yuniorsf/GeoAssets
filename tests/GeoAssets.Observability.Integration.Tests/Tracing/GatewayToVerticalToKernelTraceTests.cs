using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using GeoAssets.Observability.Integration.Tests.Hosts;
using GeoAssets.Testing.Telemetry;
using Xunit;

namespace GeoAssets.Observability.Integration.Tests.Tracing;

/// <summary>
/// XD01-530: one request through Gateway → NeutralOperator.Server → kernel (<c>GeoAssets.Server</c>) is one W3C trace. The three
/// real hosts run in this process with their production observability pipelines and their production HTTP handlers — the
/// vertical and the kernel on Kestrel, so the gateway's YARP forwarder and the vertical's kernel client send over the network
/// and inject <c>traceparent</c> themselves. The request carries a known <c>traceparent</c>; every hop's server span joins its
/// trace as the child of the previous hop's client span, and each downstream request carried that client span's context.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Observability")]
public sealed class GatewayToVerticalToKernelTraceTests
{
    private const string GatewayPath = "/api/v/neutral-operator/workflow/service-orders";
    private const string VerticalPath = "/api/workflow/service-orders";
    private const string KernelIdentityPath = "/api/identity/me";
    private const string CallerToken = "owner-reader";

    [Fact]
    public async Task ARequestWithATraceparent_IsOneTraceAcrossGatewayVerticalAndKernel_EachHopTheChildOfThePreviousHopsClientSpan()
    {
        await using var kernel = await KernelTelemetryHost.StartAsync();
        await using var vertical = await NeutralOperatorTelemetryHost.StartBehindKernelAsync(kernel.Address);
        await using var gateway = GatewayTelemetryHost.Start(kernel.Address, vertical.Address);
        var caller = W3CTraceparent.New();

        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(GatewayPath, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CallerToken);
        request.Headers.Add("traceparent", caller.Header);
        using var response = await client.SendAsync(request);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, "the body was: {0}", body);

        var gatewayServer = await ServerSpanAsync(gateway.Telemetry, caller.TraceId, GatewayPath);
        var verticalServer = await ServerSpanAsync(vertical.Telemetry, caller.TraceId, VerticalPath);
        var kernelServer = await ServerSpanAsync(kernel.Telemetry, caller.TraceId, KernelIdentityPath);
        var trace = Union(gateway.Telemetry, vertical.Telemetry, kernel.Telemetry).Where(s => s.TraceId == caller.TraceId).ToList();

        // Hop 0: the gateway continues the caller's trace.
        gatewayServer.ParentSpanId.Should().Be(caller.ParentSpanId, "the gateway's server span is the child of the caller's span");
        gatewayServer.HasRemoteParent.Should().BeTrue();

        // Hop 1: gateway → vertical.
        var gatewayClient = ClientSpanParentOf(verticalServer, trace, "the gateway's forwarder");
        DescendsFrom(gatewayClient, gatewayServer, trace).Should().BeTrue("the forward is made inside the gateway's request");
        verticalServer.HasRemoteParent.Should().BeTrue();
        gatewayClient.GetTagItem("server.port").Should().Be(vertical.Address.Port);

        // Hop 2: vertical → kernel (the caller's identity, asked with the caller's token).
        var verticalClient = ClientSpanParentOf(kernelServer, trace, "the vertical's kernel client");
        DescendsFrom(verticalClient, verticalServer, trace).Should().BeTrue("the kernel is called inside the vertical's request");
        kernelServer.HasRemoteParent.Should().BeTrue();
        verticalClient.GetTagItem("server.port").Should().Be(kernel.Address.Port);

        // What was on the wire: each downstream request carried its client span's context, the gateway's the caller's.
        gateway.Telemetry.Incoming.Should().Contain(new IncomingTraceparent(GatewayPath, caller.Header));
        vertical.Telemetry.Incoming.Should().Contain(new IncomingTraceparent(VerticalPath, W3CTraceparent.Format(caller.TraceId, gatewayClient.SpanId)));
        kernel.Telemetry.Incoming.Should().Contain(new IncomingTraceparent(KernelIdentityPath, W3CTraceparent.Format(caller.TraceId, verticalClient.SpanId)));
        vertical.Telemetry.Incoming.Where(r => string.Equals(r.Path, VerticalPath, StringComparison.Ordinal))
            .Should().NotContain(r => string.Equals(r.Traceparent, caller.Header, StringComparison.Ordinal), "the gateway never passes the caller's traceparent through unchanged");
    }

    /// <summary>The server span of <paramref name="path"/> in <paramref name="traceId"/>, once the host's pipeline exported it (it ends after the response is sent).</summary>
    private static async Task<Activity> ServerSpanAsync(TelemetryCapture telemetry, ActivityTraceId traceId, string path)
    {
        var deadline = Task.Delay(TimeSpan.FromSeconds(10));
        while (true)
        {
            var spans = telemetry.SpansOf(traceId)
                .Where(s => s.Kind == ActivityKind.Server && string.Equals(s.GetTagItem("url.path") as string, path, StringComparison.Ordinal))
                .ToList();
            if (spans.Count > 0)
            {
                spans.Should().ContainSingle("one request reached {0} in this trace", path);
                return spans[0];
            }

            if (deadline.IsCompleted)
            {
                throw new TimeoutException(
                    $"No server span of {path} in trace {traceId}; exported: {string.Join(", ", telemetry.Spans.Select(s => $"{s.Kind} {s.DisplayName} {s.TraceId}"))}");
            }

            await Task.Delay(20);
        }
    }

    /// <summary>The span <paramref name="server"/> is the child of: the HttpClient span of the previous hop (<c>System.Net.Http</c>, kind Client).</summary>
    private static Activity ClientSpanParentOf(Activity server, IReadOnlyList<Activity> trace, string what)
    {
        var parent = trace.SingleOrDefault(s => s.SpanId == server.ParentSpanId);
        parent.Should().NotBeNull("{0} must export the client span the next hop's server span names as its parent", what);
        parent!.Kind.Should().Be(ActivityKind.Client, "{0}'s outgoing request is a client span", what);
        parent.Source.Name.Should().Be("System.Net.Http", "{0} sends through the HttpClient instrumentation", what);
        return parent;
    }

    private static bool DescendsFrom(Activity span, Activity ancestor, IReadOnlyList<Activity> trace)
    {
        var bySpanId = trace.ToDictionary(s => s.SpanId);
        for (var current = span; bySpanId.TryGetValue(current.ParentSpanId, out var parent); current = parent)
        {
            if (parent.SpanId == ancestor.SpanId) return true;
        }

        return false;
    }

    private static IEnumerable<Activity> Union(params TelemetryCapture[] captures) =>
        captures.SelectMany(c => c.Spans).DistinctBy(s => s.SpanId);
}
