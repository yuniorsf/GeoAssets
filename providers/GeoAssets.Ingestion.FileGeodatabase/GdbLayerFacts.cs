using NetTopologySuite.Geometries;

namespace GeoAssets.Ingestion.FileGeodatabase;

/// <summary>
/// XD01-455: what <see cref="GdbLayerProbe"/> measured on a layer: its record count, OGR geometry type name, extent in
/// its own CRS (<c>null</c> when empty) and, over the first <see cref="Sources.GeometrySanity.SampleSize"/> shapes, how
/// many were sampled and on how many distinct metre-rounded working-CRS X positions their first coordinates fall.
/// </summary>
internal sealed record GdbLayerFacts(long RecordCount, string GeometryType, Envelope? Extent, int SampledShapes, int DistinctMetreX);
