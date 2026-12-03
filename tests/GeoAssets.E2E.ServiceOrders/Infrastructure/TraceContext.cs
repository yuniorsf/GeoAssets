using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>A W3C trace context the suite starts itself, so every hop's spans can be found by its trace id.</summary>
internal sealed record TraceContext(string TraceId, string ParentSpanId)
{
    public static TraceContext New() =>
        new(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));

    /// <summary>The <c>traceparent</c> of a sampled request that is a child of <see cref="ParentSpanId"/>.</summary>
    public string Traceparent => $"00-{TraceId}-{ParentSpanId}-01";

    /// <summary>The same trace, under another client span (a second request of the same operation).</summary>
    public TraceContext NextSpan() => this with { ParentSpanId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)) };

    public Dictionary<string, string> Header() => new(StringComparer.Ordinal) { ["traceparent"] = Traceparent };

    /// <summary>
    /// The services that reported spans of <see cref="TraceId"/> to Tempo (grafana/otel-lgtm, queried inside its container),
    /// or null while it has none.
    /// </summary>
    public async Task<IReadOnlySet<string>?> ServicesInTempoAsync(ComposeCli compose, CancellationToken ct)
    {
        string body;
        try
        {
            body = await compose.ExecAsync(
                "otel-lgtm", ["curl", "-sS", "-f", $"http://localhost:3200/api/traces/{TraceId}"], standardInput: null, ct);
        }
        catch (InvalidOperationException)
        {
            return null; // 404 until the trace is ingested
        }

        var services = (JsonNode.Parse(body)?["batches"] as JsonArray ?? [])
            .SelectMany(batch => batch?["resource"]?["attributes"] as JsonArray ?? [])
            .Where(attribute => string.Equals(attribute?["key"]?.GetValue<string>(), "service.name", StringComparison.Ordinal))
            .Select(attribute => attribute?["value"]?["stringValue"]?.GetValue<string>() ?? string.Empty)
            .ToHashSet(StringComparer.Ordinal);
        return services.Count == 0 ? null : services;
    }
}
