using System.Globalization;
using GeoAssets.Core.Rendering;

namespace GeoAssets.Server.Tiles;

/// <summary>
/// A vector tile request's <c>props</c> (XD01-512, <see cref="TileRequestedProperties"/>): the custom attributes each discrete
/// feature also carries, read and validated for <see cref="TileEndpointExtensions"/>'s <c>.mvt</c> route.
/// </summary>
public static class TilePropertiesRequest
{
    /// <summary>The problem code of a vector tile whose <c>props</c> names an invalid key.</summary>
    public const string InvalidProblemCode = "tiles.invalid-props";

    /// <summary>The problem code of a vector tile whose <c>props</c> names more keys than <see cref="TileServingOptions.MaxRequestedProperties"/>.</summary>
    public const string TooManyProblemCode = "tiles.too-many-props";

    /// <summary>
    /// The canonical keys of <paramref name="request"/>'s <c>props</c> in <paramref name="properties"/> (none without it);
    /// <c>null</c> when accepted, else the 400 problem (<see cref="InvalidProblemCode"/> or <see cref="TooManyProblemCode"/>,
    /// in its <c>code</c> extension).
    /// </summary>
    public static IResult? Read(HttpRequest request, TileServingOptions options, out IReadOnlyList<string> properties)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        var values = request.Query[TileRequestedProperties.QueryParameter];
        if (TileRequestedProperties.TryParse(values, options.MaxRequestedProperties, out properties, out var error)) return null;

        return error == TilePropertyRequestError.TooMany
            ? Problem(
                "Too many tile properties",
                string.Create(CultureInfo.InvariantCulture, $"'{TileRequestedProperties.QueryParameter}' may name at most {options.MaxRequestedProperties} properties besides id, name, assetTypeId and layerId."),
                TooManyProblemCode)
            : Problem(
                "Invalid tile properties",
                string.Create(CultureInfo.InvariantCulture, $"'{TileRequestedProperties.QueryParameter}' must be comma-separated keys of 1 to {TileRequestedProperties.MaxKeyLength} of A-Z a-z 0-9 _ . : -."),
                InvalidProblemCode);
    }

    private static IResult Problem(string title, string detail, string code) =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: title,
            detail: detail,
            extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = code });
}
