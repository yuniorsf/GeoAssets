namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// The custom attributes one tile set's vector tiles are asked for (XD01-512, <see cref="MapLibreTileProperties.Plan"/>):
/// <see cref="Requested"/> go in the tiles' <c>?props=</c>; <see cref="OverLimit"/> are past the cap, drawn from the overlay only.
/// </summary>
/// <param name="Requested">The canonical keys asked for (at most the cap); empty = no <c>props</c>.</param>
/// <param name="OverLimit">The canonical keys past the cap, in canonical order.</param>
public sealed record MapLibreTilePropertyPlan(IReadOnlyList<string> Requested, IReadOnlyList<string> OverLimit)
{
    /// <summary>Nothing asked for.</summary>
    public static MapLibreTilePropertyPlan None { get; } = new([], []);
}
