using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Models;
using Xunit;

namespace GeoAssets.Core.Tests.Models;

/// <summary>
/// XD01-511 — <see cref="MarkerShape.Custom"/>: serialized <c>custom</c>, not among <see cref="MarkerShapes.All"/> (no
/// picker entry) nor parsed by <see cref="MarkerShapes.TryParse"/>, read as none set on the catalog
/// (<see cref="MarkerShapes.Catalog"/>, <see cref="MarkerShapes.Of"/>), and drawn as itself by
/// <see cref="MarkerShapes.Effective"/>.
/// </summary>
public sealed class MarkerShapeCustomTests
{
    private static readonly AssetType Poste = new() { Id = Guid.NewGuid(), Name = "Poste", Color = "#89b4fa" };

    [Fact]
    public void Name_IsCustom() => MarkerShapes.Name(MarkerShape.Custom).Should().Be("custom");

    [Fact]
    public void All_DoesNotListCustom() => MarkerShapes.All.Should().NotContain(MarkerShape.Custom);

    [Theory]
    [InlineData("custom")]
    [InlineData("CUSTOM")]
    [InlineData(" Custom ")]
    public void TryParse_Custom_IsNoShape(string name)
    {
        MarkerShapes.TryParse(name, out _).Should().BeFalse("a Project shape needs its id — it is no catalog value");
    }

    [Fact]
    public void TryParse_TheOtherShapes_AreUnchanged()
    {
        foreach (var shape in MarkerShapes.All)
        {
            MarkerShapes.TryParse(MarkerShapes.Name(shape), out var parsed).Should().BeTrue();
            parsed.Should().Be(shape);
        }
    }

    [Theory]
    [InlineData(MarkerShape.Custom, null)]
    [InlineData(MarkerShape.Square, MarkerShape.Square)]
    [InlineData(MarkerShape.Icon, MarkerShape.Icon)]
    [InlineData(MarkerShape.Circle, MarkerShape.Circle)]
    [InlineData(null, null)]
    public void Catalog_StripsOnlyCustom(MarkerShape? shape, MarkerShape? expected) =>
        MarkerShapes.Catalog(shape).Should().Be(expected);

    [Fact]
    public void Of_ACatalogCustom_ReadsAsNoneSet()
    {
        var customType = new AssetType { Id = Guid.NewGuid(), Name = "t", Color = "#000", MarkerShape = MarkerShape.Custom };
        var squareType = new AssetType { Id = Guid.NewGuid(), Name = "t", Color = "#000", MarkerShape = MarkerShape.Square };

        MarkerShapes.Of(new Layer { MarkerShape = MarkerShape.Custom }, squareType).Should().Be(MarkerShape.Square, "the layer's custom falls through to the type");
        MarkerShapes.Of(null, customType).Should().BeNull();
        MarkerShapes.Of(new Layer { MarkerShape = MarkerShape.Custom }, customType).Should().BeNull();
        MarkerShapes.Of(new Layer { MarkerShape = MarkerShape.Star }, customType).Should().Be(MarkerShape.Star);
        MarkerShapes.Of(new Layer(), Poste).Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/icons/pole.svg")]
    public void Effective_Custom_IsCustom_WhateverTheIcon(string? iconUrl) =>
        MarkerShapes.Effective(MarkerShape.Custom, iconUrl).Should().Be(MarkerShape.Custom);

    [Fact]
    public void Json_CustomIsWrittenAndReadLowerCase()
    {
        JsonSerializer.Serialize(MarkerShape.Custom).Should().Be("\"custom\"");
        JsonSerializer.Deserialize<MarkerShape>("\"custom\"").Should().Be(MarkerShape.Custom);
        var style = JsonSerializer.Deserialize<ProjectStyleOverride>("""{"MarkerShape":"custom","MarkerSymbolId":"5a5a5a5a-0000-0000-0000-000000000001"}""")!;
        style.MarkerShape.Should().Be(MarkerShape.Custom);
        style.MarkerSymbolId.Should().Be(Guid.Parse("5a5a5a5a-0000-0000-0000-000000000001"));
    }

    [Fact]
    public void StyleOverride_ASymbolIdIsNullUnlessSet() => new ProjectStyleOverride().MarkerSymbolId.Should().BeNull();
}
