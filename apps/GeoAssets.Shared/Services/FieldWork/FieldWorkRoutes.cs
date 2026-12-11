namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-642: the field-work pages' routes (MAUI's <c>Pages/FieldWork*</c>, <c>PoleCensusInspection</c>), so the navigation,
/// the order list and the map's pole link all point at the same places.
/// </summary>
public static class FieldWorkRoutes
{
    /// <summary>The list of the field-work orders synced to the device.</summary>
    public const string Orders = "/field-work";

    /// <summary>The FTTH drop checklist.</summary>
    public const string Checklist = "/field-work/checklist";

    /// <summary>The execution page of one order.</summary>
    public static string Execution(string orderId) => $"/field-work/execution/{Uri.EscapeDataString(orderId)}";

    /// <summary>The census of one pole (a feature id).</summary>
    public static string PoleCensus(string poleId) => $"/field-work/pole-census/{Uri.EscapeDataString(poleId)}";

    /// <summary>Whether <paramref name="orderTypeId"/> is a field-work order type (the execution page's own test).</summary>
    public static bool IsFieldWorkOrderType(string? orderTypeId) =>
        orderTypeId is not null && orderTypeId.StartsWith("field-work", StringComparison.Ordinal);
}
