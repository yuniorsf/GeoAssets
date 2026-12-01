namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>Makes a <see cref="LayerCatalogPromotionPlan"/>'s catalog writes on a source's provider (XD01-506).</summary>
public interface ILayerCatalogWriter
{
    /// <summary>
    /// Writes <paramref name="plan"/> to <paramref name="source"/>'s catalog, in the plan's order (layers, rules, deletions),
    /// each write done before the next starts. Throws when the server refuses one (the writes before it stay).
    /// </summary>
    Task WriteAsync(LayerStyleSource source, LayerCatalogPromotionPlan plan, CancellationToken ct);
}
