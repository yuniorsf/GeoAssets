using System.Text.Json;

namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>The camel-case JSON the stack's APIs speak.</summary>
internal static class JsonDefaults
{
    public static JsonSerializerOptions Web { get; } = new(JsonSerializerDefaults.Web);
}
