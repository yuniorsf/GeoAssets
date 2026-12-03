namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>One record of the workflow topic: its headers and its raw value.</summary>
internal sealed record TopicRecord(IReadOnlyDictionary<string, string> Headers, byte[] Value)
{
    public string? MessageType => Headers.TryGetValue("messageType", out var type) ? type : null;

    public string? CatalogInstanceId => Headers.TryGetValue("catalogInstanceId", out var instance) ? instance : null;
}
