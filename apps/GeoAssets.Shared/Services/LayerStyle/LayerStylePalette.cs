namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>A color palette the classification wizard draws class colors from (XD01-506).</summary>
/// <param name="Id">The id stored in <see cref="Core.Models.ProjectClassificationScheme.PaletteId"/>.</param>
/// <param name="NameKey">The localization key of its name.</param>
/// <param name="Kind">How it hands out colors.</param>
/// <param name="Anchors">Its colors (<c>#rrggbb</c>), in ramp order; empty for <see cref="LayerStylePaletteKind.Custom"/>.</param>
public sealed record LayerStylePalette(string Id, string NameKey, LayerStylePaletteKind Kind, IReadOnlyList<string> Anchors);
