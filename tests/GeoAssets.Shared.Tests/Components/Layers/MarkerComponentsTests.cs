using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Components.Layers;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerLegend;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Layers;

/// <summary>
/// XD01-509 — the marker controls: <see cref="MarkerShapePicker"/> (a radio group, one labelled radio per shape, the set or
/// inherited one checked, ↺ back to inherit), <see cref="MarkerIconPreview"/> (the image only from an allowed origin, an
/// alert naming a refused one — never requested —, a hint without a URL) and <see cref="LayerLegendSwatchIcon"/> (a shape
/// as an SVG polygon, an allowed icon as an image, a refused icon as a circle).
/// </summary>
public sealed class MarkerComponentsTests : BunitContext
{
    private sealed class ArgsLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => args.Length == 0 ? key : $"{key}:{string.Join('|', args)}";
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    public MarkerComponentsTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsLocalizer());
    }

    private void AllowIconsFrom(params string[] origins) =>
        Services.AddSingleton(new MarkerIconOrigins(new Uri("http://localhost/"), origins));

    // ── MarkerShapePicker ────────────────────────────────────────────────────────────────────────────────────

    private IRenderedComponent<MarkerShapePicker> RenderPicker(
        MarkerShape? value, Action<MarkerShape?> changed, MarkerShape inherited = MarkerShape.Circle, bool allowInherit = false) =>
        Render<MarkerShapePicker>(p => p
            .Add(c => c.IdPrefix, "t")
            .Add(c => c.Value, value)
            .Add(c => c.Inherited, inherited)
            .Add(c => c.AllowInherit, allowInherit)
            .Add(c => c.ValueChanged, changed));

    [Fact]
    public void Picker_IsARadioGroup_OfEveryShape_InOrder_EachLabelled()
    {
        var picker = RenderPicker(null, _ => { });

        var group = picker.Find("#t-shape");
        group.GetAttribute("role").Should().Be("radiogroup");
        group.GetAttribute("aria-label").Should().Be("layerStyle.markerShape");
        var radios = picker.FindAll("[role='radio']");
        radios.Select(r => r.Id).Should().Equal(
            "t-shape-circle", "t-shape-square", "t-shape-triangle", "t-shape-diamond", "t-shape-star", "t-shape-cross", "t-shape-icon");
        radios.Should().OnlyContain(r => string.Equals(r.GetAttribute("type"), "button", StringComparison.Ordinal));
        picker.Find("#t-shape-star").GetAttribute("aria-label").Should().Be("layerStyle.markerShape.star");
        picker.Find("#t-shape-star").GetAttribute("title").Should().Be("layerStyle.markerShape.star");
    }

    [Fact]
    public void Picker_EachBuiltInShape_IsDrawnAsAPolygon_TheCircleAsACircle()
    {
        var picker = RenderPicker(null, _ => { });

        picker.Find("#t-shape-circle svg circle").Should().NotBeNull();
        foreach (var name in new[] { "square", "triangle", "diamond", "star", "cross" })
            picker.Find($"#t-shape-{name} svg polygon").GetAttribute("points").Should().NotBeNullOrWhiteSpace();
        picker.FindAll("#t-shape-icon svg rect").Should().ContainSingle();
    }

    [Fact]
    public void Picker_TheSetShape_IsTheOnlyOneChecked()
    {
        var picker = RenderPicker(MarkerShape.Triangle, _ => { });

        picker.FindAll("[role='radio'][aria-checked='true']").Select(r => r.Id).Should().Equal("t-shape-triangle");
        picker.FindAll("[role='radio'][aria-checked='false']").Should().HaveCount(6);
        picker.Find("#t-shape-triangle").ClassList.Should().Contain("btn-primary");
        picker.Find("#t-shape-circle").ClassList.Should().Contain("btn-outline-secondary");
    }

    [Fact]
    public void Picker_WithoutAValue_ChecksTheInheritedShape()
    {
        var picker = RenderPicker(null, _ => { }, inherited: MarkerShape.Diamond);

        picker.FindAll("[role='radio'][aria-checked='true']").Select(r => r.Id).Should().Equal("t-shape-diamond");
    }

    [Fact]
    public void Picker_Clicking_RaisesThePickedShape()
    {
        var picked = new List<MarkerShape?>();
        var picker = RenderPicker(null, picked.Add);

        picker.Find("#t-shape-star").Click();
        picker.Find("#t-shape-icon").Click();

        picked.Should().Equal(MarkerShape.Star, MarkerShape.Icon);
    }

    [Fact]
    public void Picker_TheInheritButton_OnlyWhenAllowed_AndSet_RaisesNull()
    {
        var picked = new List<MarkerShape?>();

        RenderPicker(MarkerShape.Star, picked.Add).FindAll("#t-shape-inherit").Should().BeEmpty("inherit is not allowed");
        RenderPicker(null, picked.Add, allowInherit: true).FindAll("#t-shape-inherit").Should().BeEmpty("nothing is set");

        var picker = RenderPicker(MarkerShape.Star, picked.Add, allowInherit: true);
        var reset = picker.Find("#t-shape-inherit");
        reset.GetAttribute("aria-label").Should().Be("layerStyle.inherit");
        reset.Click();

        picked.Should().Equal(new MarkerShape?[] { null });
    }

    // ── MarkerIconPreview ────────────────────────────────────────────────────────────────────────────────────

    private IRenderedComponent<MarkerIconPreview> RenderPreview(string? iconUrl) =>
        Render<MarkerIconPreview>(p => p.Add(c => c.IdPrefix, "t").Add(c => c.IconUrl, iconUrl));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Preview_WithoutAUrl_IsAHint(string? iconUrl)
    {
        var preview = RenderPreview(iconUrl);

        preview.Find("#t-icon-preview").TextContent.Trim().Should().Be("layerStyle.iconMissing");
        preview.FindAll("img").Should().BeEmpty();
        preview.FindAll("[role='alert']").Should().BeEmpty();
    }

    [Theory]
    [InlineData("/icons/pole.svg", "http://localhost/icons/pole.svg")]
    [InlineData("icons/pole.png", "http://localhost/icons/pole.png")]
    [InlineData("https://icons.example.test/pole.svg", "https://icons.example.test/pole.svg")]
    public void Preview_AnAllowedOrigin_ShowsTheImage_Resolved(string iconUrl, string expected)
    {
        AllowIconsFrom("https://icons.example.test");

        var img = RenderPreview(iconUrl).Find("#t-icon-preview img.marker-icon-preview-image");

        img.GetAttribute("src").Should().Be(expected);
        img.GetAttribute("alt").Should().Be("layerStyle.iconPreview");
        img.GetAttribute("referrerpolicy").Should().Be("no-referrer");
    }

    [Fact]
    public void Preview_ARefusedOrigin_IsAnAlertNamingIt_AndNoImage()
    {
        AllowIconsFrom("https://icons.example.test");

        var preview = RenderPreview("https://evil.example.test/icons/pole.svg?x=1");

        preview.FindAll("img").Should().BeEmpty("a refused icon is never requested");
        var alert = preview.Find("#t-icon-preview .marker-icon-refused");
        alert.GetAttribute("role").Should().Be("alert");
        alert.TextContent.Trim().Should().Be("layerStyle.iconOriginRefused:https://evil.example.test");
    }

    [Theory]
    [InlineData("data:image/svg+xml;base64,PHN2Zz48L3N2Zz4=")]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://localhost:8080/pole.svg")]
    public void Preview_ANonHttpOrOtherPortUrl_IsRefused_AndNeverRequested(string iconUrl)
    {
        var preview = RenderPreview(iconUrl);

        preview.FindAll("img").Should().BeEmpty();
        preview.Find(".marker-icon-refused").GetAttribute("role").Should().Be("alert");
    }

    [Fact]
    public void Preview_WithoutTheHostsOrigins_OnlyThePagesOriginIsAllowed()
    {
        RenderPreview("/icons/pole.svg").FindAll("img").Should().ContainSingle();
        RenderPreview("https://icons.example.test/pole.svg").FindAll("img").Should().BeEmpty();
    }

    // ── LayerLegendSwatchIcon ────────────────────────────────────────────────────────────────────────────────

    private IRenderedComponent<LayerLegendSwatchIcon> RenderSwatch(MarkerShape? shape, string? icon = null, GeometryType geometry = GeometryType.Point) =>
        Render<LayerLegendSwatchIcon>(p => p.Add(
            c => c.Swatch, new LayerLegendSwatch(geometry, "#ff0000", "#00ff00", 0.5, 2, 6, null, icon, MarkerShape: shape)));

    [Theory]
    [InlineData(MarkerShape.Square)]
    [InlineData(MarkerShape.Triangle)]
    [InlineData(MarkerShape.Diamond)]
    [InlineData(MarkerShape.Star)]
    [InlineData(MarkerShape.Cross)]
    public void Swatch_AShape_IsAPolygon_InTheSwatchsColor(MarkerShape shape)
    {
        var swatch = RenderSwatch(shape);

        var polygon = swatch.Find("svg.legend-swatch polygon.legend-swatch-shape");
        polygon.GetAttribute("fill").Should().Be("#ff0000");
        polygon.GetAttribute("points").Should().Be(LayerLegendSwatchSvg.ShapePoints(new LayerLegendSwatch(GeometryType.Point, "#ff0000", "#00ff00", 0.5, 2, 6, null, null), shape));
        swatch.FindAll("circle").Should().BeEmpty();
    }

    [Fact]
    public void Swatch_NoShape_IsTheCircle_AsBefore()
    {
        var swatch = RenderSwatch(null);

        swatch.Find("svg.legend-swatch circle").GetAttribute("fill").Should().Be("#ff0000");
        swatch.FindAll("polygon, img").Should().BeEmpty();
    }

    [Fact]
    public void Swatch_AnAllowedIcon_IsAnImage()
    {
        AllowIconsFrom("https://icons.example.test");

        var img = RenderSwatch(MarkerShape.Icon, "https://icons.example.test/pole.png").Find("img.legend-swatch.legend-swatch-icon");

        img.GetAttribute("src").Should().Be("https://icons.example.test/pole.png");
        img.GetAttribute("aria-hidden").Should().Be("true");
        img.GetAttribute("referrerpolicy").Should().Be("no-referrer");
    }

    [Fact]
    public void Swatch_AnIconUrlAlone_IsAnImage_FromThePagesOrigin()
    {
        RenderSwatch(null, "/icons/pole.svg").Find("img.legend-swatch-icon").GetAttribute("src").Should().Be("http://localhost/icons/pole.svg");
    }

    [Theory]
    [InlineData(MarkerShape.Icon, "https://evil.example.test/pole.png")]
    [InlineData(null, "https://evil.example.test/pole.png")]
    [InlineData(MarkerShape.Icon, null)]
    public void Swatch_ARefusedOrMissingIcon_IsACircle_NeverRequested(MarkerShape? shape, string? icon)
    {
        AllowIconsFrom("https://icons.example.test");

        var swatch = RenderSwatch(shape, icon);

        swatch.FindAll("img, image").Should().BeEmpty();
        swatch.Find("svg.legend-swatch circle").Should().NotBeNull();
    }

    [Fact]
    public void Swatch_AShapeOverAnIconUrl_IsTheShape()
    {
        AllowIconsFrom("https://icons.example.test");

        var swatch = RenderSwatch(MarkerShape.Star, "https://icons.example.test/pole.png");

        swatch.FindAll("img").Should().BeEmpty();
        swatch.FindAll("polygon.legend-swatch-shape").Should().ContainSingle();
    }

    [Theory]
    [InlineData(GeometryType.LineString)]
    [InlineData(GeometryType.Polygon)]
    public void Swatch_ALineOrArea_IgnoresTheMarker(GeometryType geometry)
    {
        var swatch = RenderSwatch(MarkerShape.Star, "/icons/pole.svg", geometry);

        swatch.FindAll("polygon, img, circle").Should().BeEmpty();
        swatch.FindAll("svg.legend-swatch path").Should().ContainSingle();
    }
}
