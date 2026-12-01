using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-506 — <see cref="LayerClassificationSchemes"/>: the endpoint request (2..12 classes; unique values → max categories,
/// ranges → classes), the static scheme built from the server's classes (labels formatted, invariant by default), re-coloring.
/// </summary>
public sealed class LayerClassificationSchemesTests
{
    private const string Coelba = "coelba.local";
    private static readonly Guid TypeId = Guid.NewGuid();

    [Theory]
    [InlineData(ProjectClassificationMethod.UniqueValues, AttributeClassificationMethod.UniqueValues)]
    [InlineData(ProjectClassificationMethod.EqualInterval, AttributeClassificationMethod.EqualInterval)]
    [InlineData(ProjectClassificationMethod.Quantiles, AttributeClassificationMethod.Quantiles)]
    public void ToRequestMethod_MapsEachMethod(ProjectClassificationMethod method, AttributeClassificationMethod expected)
    {
        LayerClassificationSchemes.ToRequestMethod(method).Should().Be(expected);
    }

    [Fact]
    public void Request_UniqueValues_AsksForAtMostThatManyCategories()
    {
        var request = LayerClassificationSchemes.Request("  material ", ProjectClassificationMethod.UniqueValues, 7);

        request.Should().Be(new AttributeClassificationRequest("material", AttributeClassificationMethod.UniqueValues, MaxCategories: 7));
        request.FindDefect(TypeId.ToString()).Should().BeNull();
    }

    [Theory]
    [InlineData(ProjectClassificationMethod.EqualInterval, AttributeClassificationMethod.EqualInterval)]
    [InlineData(ProjectClassificationMethod.Quantiles, AttributeClassificationMethod.Quantiles)]
    public void Request_Ranges_AskForThatManyClasses(ProjectClassificationMethod method, AttributeClassificationMethod expected)
    {
        LayerClassificationSchemes.Request("height", method, 4)
            .Should().Be(new AttributeClassificationRequest("height", expected, Classes: 4));
    }

    [Theory]
    [InlineData(-1, 2)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(12, 12)]
    [InlineData(13, 12)]
    [InlineData(100, 12)]
    public void Request_ClampsTheClassCount(int asked, int expected)
    {
        LayerClassificationSchemes.Request("h", ProjectClassificationMethod.Quantiles, asked).Classes.Should().Be(expected);
        LayerClassificationSchemes.Request("h", ProjectClassificationMethod.UniqueValues, asked).MaxCategories.Should().Be(expected);
    }

    [Fact]
    public void Request_NullField_Throws()
    {
        var act = () => LayerClassificationSchemes.Request(null!, ProjectClassificationMethod.Quantiles, 3);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Build_Categories_OneClassPerValue_ColoredFromThePalette()
    {
        var classification = new AttributeClassification(
            TypeId.ToString(), "material", AttributeClassificationMethod.UniqueValues, 5, Truncated: false,
            [AttributeClass.Category("wood", 3), AttributeClass.Category("steel", 2)]);

        var scheme = LayerClassificationSchemes.Build(
            classification, Coelba, TypeId, ProjectClassificationMethod.UniqueValues, LayerStylePalettes.Set2Id, minSize: null, maxSize: null, format: null);

        scheme.TenantDomain.Should().Be(Coelba);
        scheme.AssetTypeId.Should().Be(TypeId);
        scheme.FieldName.Should().Be("material");
        scheme.Method.Should().Be(ProjectClassificationMethod.UniqueValues);
        scheme.PaletteId.Should().Be(LayerStylePalettes.Set2Id);
        scheme.MinSize.Should().BeNull();
        scheme.MaxSize.Should().BeNull();
        var set2 = LayerStylePalettes.Colors(LayerStylePalettes.Set2Id, 2);
        scheme.Classes.Should().BeEquivalentTo(
            new[]
            {
                new ProjectClassificationClass { Value = "wood", Label = "wood", Color = set2[0], Count = 3 },
                new ProjectClassificationClass { Value = "steel", Label = "steel", Color = set2[1], Count = 2 },
            },
            o => o.WithStrictOrdering());
        scheme.Classes.Should().OnlyContain(c => c.Visible && c.Selectable);
    }

    [Fact]
    public void Build_Ranges_KeepsBoundsAndLabelsThem_WithTheSizeRamp()
    {
        var classification = new AttributeClassification(
            TypeId.ToString(), "height", AttributeClassificationMethod.EqualInterval, 9, Truncated: false,
            [AttributeClass.Range(0, 10.123456, 4), AttributeClass.Range(10.123456, 1500.5, 5)]);

        var scheme = LayerClassificationSchemes.Build(
            classification, null, TypeId, ProjectClassificationMethod.EqualInterval, LayerStylePalettes.ViridisId, 4, 16, format: null);

        scheme.MinSize.Should().Be(4);
        scheme.MaxSize.Should().Be(16);
        scheme.Classes.Select(c => c.Label).Should().Equal("0 – 10.1235", "10.1235 – 1500.5");
        scheme.Classes[0].Should().Match<ProjectClassificationClass>(c => c.Value == null && c.Min == 0 && c.Max == 10.123456 && c.Count == 4);
        scheme.Classes.Select(c => c.Color).Should().Equal(LayerStylePalettes.Colors(LayerStylePalettes.ViridisId, 2));
    }

    [Fact]
    public void Build_WithAFormat_FormatsTheRangeNumbersWithIt()
    {
        var classification = new AttributeClassification(
            TypeId.ToString(), "height", AttributeClassificationMethod.Quantiles, 1, Truncated: false, [AttributeClass.Range(1.5, 2.25, 1)]);

        var scheme = LayerClassificationSchemes.Build(
            classification, null, TypeId, ProjectClassificationMethod.Quantiles, LayerStylePalettes.ViridisId, null, null,
            CultureInfo.GetCultureInfo("pt-BR"));

        scheme.Classes[0].Label.Should().Be("1,5 – 2,25");
    }

    [Fact]
    public void Build_NullClassification_Throws()
    {
        var act = () => LayerClassificationSchemes.Build(null!, null, TypeId, ProjectClassificationMethod.Quantiles, "viridis", null, null, format: null);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Recolor_DrawsEveryClassFromThePalette_AndRecordsIt()
    {
        var scheme = new ProjectClassificationScheme
        {
            PaletteId = LayerStylePalettes.Set2Id,
            Classes = [new() { Color = "#000000" }, new() { Color = "#111111" }, new() { Color = "#222222" }],
        };

        LayerClassificationSchemes.Recolor(scheme, LayerStylePalettes.BluesId);

        scheme.PaletteId.Should().Be(LayerStylePalettes.BluesId);
        scheme.Classes.Select(c => c.Color).Should().Equal(LayerStylePalettes.Colors(LayerStylePalettes.BluesId, 3));
    }

    [Fact]
    public void Recolor_Custom_KeepsTheColors()
    {
        var scheme = new ProjectClassificationScheme { PaletteId = "viridis", Classes = [new() { Color = "#abcdef" }, new() { Color = "#fedcba" }] };

        LayerClassificationSchemes.Recolor(scheme, LayerStylePalettes.CustomId);

        scheme.PaletteId.Should().Be(LayerStylePalettes.CustomId);
        scheme.Classes.Select(c => c.Color).Should().Equal("#abcdef", "#fedcba");
    }

    [Fact]
    public void Recolor_NullScheme_Throws()
    {
        var act = () => LayerClassificationSchemes.Recolor(null!, "viridis");

        act.Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData("wood", null, null, "wood")]
    [InlineData(null, 0.0, 1.0, "0 – 1")]
    [InlineData(null, -2.5, 3.33333333, "-2.5 – 3.3333")]
    [InlineData(null, null, 5.0, "? – 5")]
    [InlineData(null, 1e6, null, "1000000 – ?")]
    public void LabelOf_ValueElseInvariantRange(string? value, double? min, double? max, string expected)
    {
        LayerClassificationSchemes.LabelOf(new AttributeClass(value, min, max, 1), format: null).Should().Be(expected);
    }

    [Fact]
    public void LabelOf_IgnoresTheCurrentCulture_WithoutAFormat()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pt-BR");

            LayerClassificationSchemes.LabelOf(AttributeClass.Range(0.5, 1.25, 1), format: null).Should().Be("0.5 – 1.25");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void LabelOf_NullClass_Throws()
    {
        var act = () => LayerClassificationSchemes.LabelOf(null!, format: null);

        act.Should().Throw<ArgumentNullException>();
    }
}
