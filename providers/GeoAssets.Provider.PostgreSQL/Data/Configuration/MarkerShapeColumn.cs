using GeoAssets.Core.Models;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace GeoAssets.Provider.PostgreSQL.Data.Configuration;

/// <summary>
/// How a <see cref="MarkerShape"/> is stored in the <c>MarkerShape</c> columns of <c>layer</c> and <c>asset_type</c>
/// (XD01-509): its serialized name (<see cref="MarkerShapes.Name"/>, e.g. <c>triangle</c>); <c>NULL</c> = none set. A
/// name no shape has reads as a circle.
/// </summary>
internal static class MarkerShapeColumn
{
    /// <summary>The column's length: the longest name, with room to spare.</summary>
    public const int MaxLength = 16;

    public static ValueConverter<MarkerShape, string> Converter { get; } =
        new(shape => MarkerShapes.Name(shape), name => Parse(name));

    private static MarkerShape Parse(string name) => MarkerShapes.TryParse(name, out var shape) ? shape : MarkerShape.Circle;
}
