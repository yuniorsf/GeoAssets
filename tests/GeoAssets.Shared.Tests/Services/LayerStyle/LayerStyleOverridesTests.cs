using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-506 — <see cref="LayerStyleOverrides"/>: copies, the stored form (blank strings inherit, a blank dash means solid,
/// an override changing nothing is <c>null</c>), clearing everything or only what a catalog layer holds.
/// </summary>
public sealed class LayerStyleOverridesTests
{
    private static ProjectStyleOverride Full() => new()
    {
        Color = "#111111", FillColor = "#222222", FillOpacity = 0.4, Weight = 2, Radius = 5, DashArray = "8, 6",
        IconUrl = "icon.png", OffsetX = 1, OffsetY = 2, LineOffset = 3, RotationAngle = 45, RotationField = "heading",
    };

    [Fact]
    public void Copy_Null_IsAnEmptyOverride()
    {
        LayerStyleOverrides.Copy(null).Should().BeEquivalentTo(new ProjectStyleOverride());
    }

    [Fact]
    public void Copy_CopiesEveryMember_IntoANewInstance()
    {
        var style = Full();

        var copy = LayerStyleOverrides.Copy(style);

        copy.Should().BeEquivalentTo(style);
        copy.Should().NotBeSameAs(style);
    }

    [Fact]
    public void Normalize_Null_OrNothingSet_IsNull()
    {
        LayerStyleOverrides.Normalize(null).Should().BeNull();
        LayerStyleOverrides.Normalize(new ProjectStyleOverride()).Should().BeNull();
        LayerStyleOverrides.Normalize(new ProjectStyleOverride { Color = " ", FillColor = "", IconUrl = "\t", RotationField = "  " })
            .Should().BeNull("blank strings inherit");
    }

    [Fact]
    public void Normalize_TrimsStrings_KeepsABlankDashAsSolid_AndLeavesTheInputAlone()
    {
        var style = new ProjectStyleOverride { Color = "  #abcdef ", DashArray = " 8, 6 ", RotationField = " heading " };

        var normalized = LayerStyleOverrides.Normalize(style)!;

        normalized.Color.Should().Be("#abcdef");
        normalized.DashArray.Should().Be("8, 6");
        normalized.RotationField.Should().Be("heading");
        normalized.Should().NotBeSameAs(style);
        style.Color.Should().Be("  #abcdef ");

        LayerStyleOverrides.Normalize(new ProjectStyleOverride { DashArray = "" })!.DashArray.Should().Be(string.Empty);
        LayerStyleOverrides.Normalize(new ProjectStyleOverride { DashArray = "  " })!.DashArray.Should().Be(string.Empty);
    }

    [Fact]
    public void Normalize_OffsetsOrRotationAlone_AreKept()
    {
        LayerStyleOverrides.Normalize(new ProjectStyleOverride { OffsetY = -2 })!.OffsetY.Should().Be(-2);
        LayerStyleOverrides.Normalize(new ProjectStyleOverride { RotationAngle = 0 })!.RotationAngle.Should().Be(0);
    }

    [Fact]
    public void Clear_ResetsEveryMember()
    {
        var style = Full();

        LayerStyleOverrides.Clear(style);

        style.Should().BeEquivalentTo(new ProjectStyleOverride());
    }

    [Fact]
    public void ClearCatalogMembers_KeepsOffsetsAndRotation()
    {
        var style = Full();

        LayerStyleOverrides.ClearCatalogMembers(style);

        style.Should().BeEquivalentTo(new ProjectStyleOverride { OffsetX = 1, OffsetY = 2, LineOffset = 3, RotationAngle = 45, RotationField = "heading" });
    }

    [Fact]
    public void Clear_AndClearCatalogMembers_NullThrows()
    {
        var clear = () => LayerStyleOverrides.Clear(null!);
        var clearCatalog = () => LayerStyleOverrides.ClearCatalogMembers(null!);

        clear.Should().Throw<ArgumentNullException>();
        clearCatalog.Should().Throw<ArgumentNullException>();
    }

    public static TheoryData<ProjectStyleOverride?, bool> CatalogChanges => new()
    {
        { null, false },
        { new ProjectStyleOverride(), false },
        { new ProjectStyleOverride { OffsetX = 1, OffsetY = 1, LineOffset = 1, RotationAngle = 1, RotationField = "h" }, false },
        { new ProjectStyleOverride { Color = "  " }, false },
        { new ProjectStyleOverride { IconUrl = "" }, false },
        { new ProjectStyleOverride { Color = "#000000" }, true },
        { new ProjectStyleOverride { FillColor = "#000000" }, true },
        { new ProjectStyleOverride { FillOpacity = 0 }, true },
        { new ProjectStyleOverride { Weight = 1 }, true },
        { new ProjectStyleOverride { Radius = 1 }, true },
        { new ProjectStyleOverride { DashArray = "" }, true },
        { new ProjectStyleOverride { IconUrl = "pin.svg" }, true },
    };

    [Theory]
    [MemberData(nameof(CatalogChanges))]
    public void ChangesCatalogMembers_OnlyForWhatALayerHolds(ProjectStyleOverride? style, bool expected)
    {
        LayerStyleOverrides.ChangesCatalogMembers(style).Should().Be(expected);
    }
}
