namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>
/// How the legend matches a scope entry's <c>TenantDomain</c> (XD01-504, the convention XD01-503 applies on the map):
/// <c>null</c> and blank both name the shared kernel, a silo's host name is matched ignoring case.
/// </summary>
public static class LayerLegendTenant
{
    /// <summary><paramref name="tenantDomain"/> as stored in a scope entry: trimmed, <c>null</c> for the shared kernel.</summary>
    public static string? Normalize(string? tenantDomain) =>
        string.IsNullOrWhiteSpace(tenantDomain) ? null : tenantDomain.Trim();

    /// <summary>Whether <paramref name="a"/> and <paramref name="b"/> name the same tenant.</summary>
    public static bool Same(string? a, string? b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
}
