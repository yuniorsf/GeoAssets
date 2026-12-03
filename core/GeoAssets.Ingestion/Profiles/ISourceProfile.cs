using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.Profiles;

/// <summary>
/// A delivery format (e.g. <c>neoenergia-gse</c>): which layers to read, the asset classes elements map to, and a
/// mapper per layer. A new distributor format is a new profile; the pipeline does not change.
/// </summary>
public interface ISourceProfile
{
    string Id { get; }

    IReadOnlyList<LayerDefinition> Layers { get; }

    IReadOnlyList<AssetClassDefinition> AssetClasses { get; }

    /// <summary>Full field names of a layer keyed by the truncated DBF names, for deliveries without lineage metadata.</summary>
    IReadOnlyDictionary<string, string> FallbackFieldAliases(string layer);

    ILayerMapper MapperFor(string layer);

    /// <summary>XD01-455: the container format of the profile's deliveries.</summary>
    DeliveryFormat Format => DeliveryFormat.Shapefile;

    /// <summary>XD01-455: the polygon layer whose extent bounds every other layer (a container's sanity check), if any.</summary>
    string? AreaLayer => null;
}
