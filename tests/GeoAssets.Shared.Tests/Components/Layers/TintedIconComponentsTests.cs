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
/// XD01-510 — tinted icons outside the map: <see cref="MarkerIconPreview"/> with <c>Tinted</c> previews the icon's silhouette
/// in <c>Color</c> over a light and a dark tile (<c>.marker-icon-preview-tinted</c>, <c>role="img"</c>, labelled
/// <c>layerStyle.iconPreviewTinted</c>; a CSS mask, <see cref="TintedIconCss"/>) — only from an allowed origin, a refused one
/// still an alert and never requested; <see cref="LayerLegendSwatchIcon"/> draws a tinted swatch's icon as a masked
/// <c>span.legend-swatch-tinted</c> in the swatch's color, an untinted one as the <c>&lt;img&gt;</c> it always was.
/// </summary>
public sealed class TintedIconComponentsTests : BunitContext
{
    private sealed class KeyLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => args.Length == 0 ? key : $"{key}:{string.Join('|', args)}";
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    public TintedIconComponentsTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());
    }

    private void AllowIconsFrom(params string[] origins) =>
        Services.AddSingleton(new MarkerIconOrigins(new Uri("http://localhost/"), origins));

    // ── MarkerIconPreview ────────────────────────────────────────────────────────────────────────────────────

    private IRenderedComponent<MarkerIconPreview> RenderPreview(string? iconUrl, bool tinted, string? color) =>
        Render<MarkerIconPreview>(p => p
            .Add(c => c.IdPrefix, "t")
            .Add(c => c.IconUrl, iconUrl)
            .Add(c => c.Tinted, tinted)
            .Add(c => c.Color, color));

    [Fact]
    public void Preview_Tinted_IsASilhouette_OverALightAndADarkTile_InTheColor()
    {
        var preview = RenderPreview("/icons/pole.svg", tinted: true, color: "#a0522d");

        var tinted = preview.Find("#t-icon-preview .marker-icon-preview-tinted");
        tinted.GetAttribute("role").Should().Be("img");
        tinted.GetAttribute("aria-label").Should().Be("layerStyle.iconPreviewTinted");
        tinted.QuerySelectorAll(".marker-icon-preview-tile").Select(t => t.GetAttribute("class"))
            .Should().Equal("marker-icon-preview-tile style-preview-light", "marker-icon-preview-tile style-preview-dark");
        var expected = TintedIconCss.Style(new Uri("http://localhost/icons/pole.svg"), "#a0522d");
        tinted.QuerySelectorAll(".marker-icon-preview-tile > .marker-icon-preview-silhouette").Select(s => s.GetAttribute("style"))
            .Should().Equal(expected, expected);
        preview.FindAll("img").Should().BeEmpty("the silhouette replaces the image");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("red")]
    [InlineData("#fff;background:url(https://evil.example.test/x)")]
    public void Preview_Tinted_WithoutAHexColor_DrawsInTheTextColor(string? color)
    {
        var style = RenderPreview("/icons/pole.svg", tinted: true, color: color).Find(".marker-icon-preview-silhouette").GetAttribute("style");

        style.Should().StartWith("background-color:currentColor;");
        style.Should().NotContain("evil.example.test");
    }

    [Fact]
    public void Preview_Tinted_AnAllowedOtherOrigin_IsMasked()
    {
        AllowIconsFrom("https://icons.example.test");

        RenderPreview("https://icons.example.test/pole.svg", tinted: true, color: "#000000").Find(".marker-icon-preview-silhouette")
            .GetAttribute("style").Should().Contain("mask-image:url(\"https://icons.example.test/pole.svg\")");
    }

    [Theory]
    [InlineData("https://evil.example.test/pole.svg")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:image/svg+xml;base64,PHN2Zz48L3N2Zz4=")]
    public void Preview_Tinted_ARefusedOrigin_IsTheAlert_AndNeverRequested(string iconUrl)
    {
        AllowIconsFrom("https://icons.example.test");

        var preview = RenderPreview(iconUrl, tinted: true, color: "#000000");

        preview.FindAll(".marker-icon-preview-tinted, img").Should().BeEmpty();
        preview.Markup.Should().NotContain("mask-image");
        preview.Find(".marker-icon-refused").GetAttribute("role").Should().Be("alert");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void Preview_Tinted_WithoutAUrl_IsTheHint(string? iconUrl)
    {
        var preview = RenderPreview(iconUrl, tinted: true, color: "#000000");

        preview.Find("#t-icon-preview").TextContent.Trim().Should().Be("layerStyle.iconMissing");
        preview.FindAll(".marker-icon-preview-tinted").Should().BeEmpty();
    }

    [Fact]
    public void Preview_Untinted_IsTheImage_AsBefore_WhateverTheColor()
    {
        var preview = RenderPreview("/icons/pole.svg", tinted: false, color: "#a0522d");

        preview.Find("img.marker-icon-preview-image").GetAttribute("src").Should().Be("http://localhost/icons/pole.svg");
        preview.FindAll(".marker-icon-preview-tinted").Should().BeEmpty();
    }

    // ── LayerLegendSwatchIcon ────────────────────────────────────────────────────────────────────────────────

    private IRenderedComponent<LayerLegendSwatchIcon> RenderSwatch(
        bool? tint, string? icon = "/icons/pole.svg", MarkerShape? shape = MarkerShape.Icon, GeometryType geometry = GeometryType.Point, string color = "#ff0000") =>
        Render<LayerLegendSwatchIcon>(p => p.Add(
            c => c.Swatch, new LayerLegendSwatch(geometry, color, "#00ff00", 0.5, 2, 6, null, icon, MarkerShape: shape, IconTint: tint)));

    [Fact]
    public void Swatch_Tinted_IsAMaskedSpan_InTheSwatchsColor()
    {
        var span = RenderSwatch(true).Find("span.legend-swatch.legend-swatch-icon.legend-swatch-tinted");

        span.GetAttribute("aria-hidden").Should().Be("true");
        span.GetAttribute("style").Should().Be(TintedIconCss.Style(new Uri("http://localhost/icons/pole.svg"), "#ff0000"));
    }

    [Fact]
    public void Swatch_Tinted_AnIconUrlAlone_IsTintedToo()
    {
        var swatch = RenderSwatch(true, shape: null);

        swatch.FindAll("span.legend-swatch-tinted").Should().ContainSingle();
        swatch.FindAll("img, svg").Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void Swatch_Untinted_IsTheImage_AsBefore(bool? tint)
    {
        var swatch = RenderSwatch(tint);

        swatch.Find("img.legend-swatch-icon").GetAttribute("src").Should().Be("http://localhost/icons/pole.svg");
        swatch.FindAll(".legend-swatch-tinted").Should().BeEmpty();
    }

    [Theory]
    [InlineData("https://evil.example.test/pole.svg", MarkerShape.Icon)]
    [InlineData(null, MarkerShape.Icon)]
    [InlineData("", MarkerShape.Icon)]
    public void Swatch_Tinted_ARefusedOrMissingIcon_IsACircle_NeverRequested(string? icon, MarkerShape shape)
    {
        AllowIconsFrom("https://icons.example.test");

        var swatch = RenderSwatch(true, icon, shape);

        swatch.FindAll(".legend-swatch-tinted, img").Should().BeEmpty();
        swatch.Markup.Should().NotContain("mask-image");
        swatch.Find("svg.legend-swatch circle").GetAttribute("fill").Should().Be("#ff0000");
    }

    [Theory]
    [InlineData(MarkerShape.Triangle)]
    [InlineData(MarkerShape.Star)]
    public void Swatch_Tinted_UnderABuiltInShape_IsTheShape(MarkerShape shape)
    {
        var swatch = RenderSwatch(true, shape: shape);

        swatch.FindAll(".legend-swatch-tinted, img").Should().BeEmpty();
        swatch.FindAll("polygon.legend-swatch-shape").Should().ContainSingle();
    }

    [Theory]
    [InlineData(GeometryType.LineString)]
    [InlineData(GeometryType.Polygon)]
    public void Swatch_Tinted_ALineOrArea_IgnoresTheIcon(GeometryType geometry)
    {
        var swatch = RenderSwatch(true, geometry: geometry);

        swatch.FindAll(".legend-swatch-tinted, img, circle").Should().BeEmpty();
        swatch.FindAll("svg.legend-swatch path").Should().ContainSingle();
    }

    [Fact]
    public void Swatch_Tinted_ANonHexColor_IsTheTextColor()
    {
        RenderSwatch(true, color: "tomato").Find(".legend-swatch-tinted").GetAttribute("style")
            .Should().StartWith("background-color:currentColor;");
    }
}
