using System.Diagnostics;

namespace GeoAssets.Testing.Telemetry;

/// <summary>A W3C trace context a test starts a request with: a fresh trace id and parent span id, sampled.</summary>
public sealed record W3CTraceparent(ActivityTraceId TraceId, ActivitySpanId ParentSpanId)
{
    public static W3CTraceparent New() => new(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom());

    /// <summary>The <c>traceparent</c> header value: <c>00-{trace-id}-{parent-id}-01</c>.</summary>
    public string Header => Format(TraceId, ParentSpanId);

    /// <summary>The <c>traceparent</c> header naming <paramref name="parentSpanId"/> as the parent, sampled.</summary>
    public static string Format(ActivityTraceId traceId, ActivitySpanId parentSpanId) => $"00-{traceId.ToHexString()}-{parentSpanId.ToHexString()}-01";
}
