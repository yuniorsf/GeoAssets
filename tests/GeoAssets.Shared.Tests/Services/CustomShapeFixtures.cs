using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>XD01-511 — Project marker shapes the Shared tests share: the ticket's "recloser" (a square with a round hole),
/// a bottom-anchored pin, and style overrides drawing them.</summary>
internal static class CustomShapeFixtures
{
    public const string Cemar = "cemar.local";

    public static readonly Guid RecloserId = Guid.Parse("5a5a5a5a-0000-0000-0000-000000000001");
    public static readonly Guid PinId = Guid.Parse("5a5a5a5a-0000-0000-0000-000000000002");

    public const string RecloserPath = "M -1 -1 L 1 -1 L 1 1 L -1 1 Z M 0.55 0 A 0.55 0.55 0 1 0 -0.55 0 A 0.55 0.55 0 1 0 0.55 0 Z";

    public static ProjectMarkerSymbol Recloser() =>
        ProjectMarkerSymbols.Create(RecloserId, "Recloser", SvgPathOutline.Parse(RecloserPath));

    public static ProjectMarkerSymbol Pin() =>
        ProjectMarkerSymbols.Create(PinId, "Pin", SvgPathOutline.Parse("M 0 0 L 10 0 L 5 10 Z"), MarkerSymbolAnchor.Bottom);

    public static ProjectMarkerSymbol Symbol(Guid id, string name = "shape") =>
        ProjectMarkerSymbols.Create(id, name, SvgPathOutline.Parse("M 0 0 L 10 0 L 10 10 Z"));

    public static ProjectStyleOverride Custom(Guid id, string? color = null) =>
        new() { MarkerShape = MarkerShape.Custom, MarkerSymbolId = id, Color = color };
}
