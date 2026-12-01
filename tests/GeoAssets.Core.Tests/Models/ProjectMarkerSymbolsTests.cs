using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;
using Xunit;

namespace GeoAssets.Core.Tests.Models;

/// <summary>
/// XD01-511 — a Project's marker shape library: <see cref="ProjectMarkerSymbols"/> (Find, IsDrawable, Create, UsesOf,
/// Uses), <see cref="ProjectMarkerSymbol"/>'s limits, <see cref="MarkerSymbolAnchor"/>'s JSON, and
/// <see cref="ProjectLayerScope.MarkerSymbols"/> reading a JSON <c>null</c> or absent library as empty.
/// </summary>
public sealed class ProjectMarkerSymbolsTests
{
    private const string Square = "M -1 -1 L 1 -1 L 1 1 L -1 1 Z";
    private const string Triangle = "M -1 -1 L 1 -1 L 0 1 Z";
    private static readonly Guid Recloser = Guid.Parse("5a5a5a5a-0000-0000-0000-000000000001");
    private static readonly Guid Switch = Guid.Parse("5a5a5a5a-0000-0000-0000-000000000002");
    private static readonly JsonSerializerOptions CamelCase = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static ProjectMarkerSymbol Symbol(Guid id, string outline = Square) =>
        new() { Id = id, Name = "s", Outline = outline, Version = SvgPathOutline.VersionOf(outline) };

    private static ProjectStyleOverride Custom(Guid id) => new() { MarkerShape = MarkerShape.Custom, MarkerSymbolId = id };

    // ── Limits ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Limits_AreTheTicketsValues()
    {
        ProjectMarkerSymbol.MaxPerProject.Should().Be(200);
        ProjectMarkerSymbol.MaxNameLength.Should().Be(80);
    }

    // ── Find ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Find_TheNamedDrawableShape_IsFound()
    {
        var recloser = Symbol(Recloser);

        ProjectMarkerSymbols.Find([Symbol(Switch, Triangle), recloser], Recloser).Should().BeSameAs(recloser);
    }

    [Fact]
    public void Find_NoLibraryNoIdOrAMissingId_IsNull()
    {
        ProjectMarkerSymbols.Find(null, Recloser).Should().BeNull();
        ProjectMarkerSymbols.Find([Symbol(Recloser)], null).Should().BeNull();
        ProjectMarkerSymbols.Find([Symbol(Recloser)], Switch).Should().BeNull();
        ProjectMarkerSymbols.Find([], Recloser).Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("M 0 0 Z")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("m -1 -1 l 2 0 l -1 2 z")]
    public void Find_AShapeWithAnUndrawableOutline_IsNull_DrawnAsACircle(string outline) =>
        ProjectMarkerSymbols.Find([Symbol(Recloser, outline)], Recloser).Should().BeNull();

    [Fact]
    public void Find_TwoShapesOfOneId_TheFirstWins()
    {
        var first = Symbol(Recloser, Triangle);

        ProjectMarkerSymbols.Find([first, Symbol(Recloser)], Recloser).Should().BeSameAs(first);
    }

    // ── IsDrawable ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Square, true)]
    [InlineData(Triangle + " " + Square, true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("garbage", false)]
    [InlineData("M -1 -1 L 1 -1 Z", false)]
    [InlineData("M -1 -1 L 1 -1 L 0 1", false)]
    [InlineData("M -1 -1 C 1 -1 1 1 0 1 Z", false)]
    public void IsDrawable_OnlyANormalizedOutline(string? outline, bool drawable) =>
        ProjectMarkerSymbols.IsDrawable(outline).Should().Be(drawable);

    [Fact]
    public void IsDrawable_AtMostEightRings()
    {
        ProjectMarkerSymbols.IsDrawable(string.Join(' ', Enumerable.Repeat(Triangle, 8))).Should().BeTrue();
        ProjectMarkerSymbols.IsDrawable(string.Join(' ', Enumerable.Repeat(Triangle, 9))).Should().BeFalse();
    }

    [Fact]
    public void IsDrawable_AtMostTwoThousandPoints()
    {
        static string Ring(int points) =>
            "M " + string.Join(" L ", Enumerable.Range(0, points).Select(i =>
                FormattableString.Invariant($"{Math.Round(Math.Cos(i * 2 * Math.PI / points), 4)} {Math.Round(Math.Sin(i * 2 * Math.PI / points), 4)}"))) + " Z";

        ProjectMarkerSymbols.IsDrawable(Ring(2000)).Should().BeTrue();
        ProjectMarkerSymbols.IsDrawable(Ring(2001)).Should().BeFalse();
        ProjectMarkerSymbols.IsDrawable(Ring(1000) + " " + Ring(1000)).Should().BeTrue();
        ProjectMarkerSymbols.IsDrawable(Ring(1000) + " " + Ring(1001)).Should().BeFalse();
    }

    [Fact]
    public void IsDrawable_AnOverlongText_IsRefusedUnread() =>
        ProjectMarkerSymbols.IsDrawable(Square + new string(' ', (MarkerOutlineLimits.MaxPoints * 32) + 1)).Should().BeFalse();

    // ── Create ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Create_AnAcceptedOutline_IsAShapeWithItsNormalizedOutlineAndVersion()
    {
        var outline = SvgPathOutline.Parse("M 0 0 H 10 V 10 H 0 Z M 3 3 H 7 V 7 H 3 Z");

        var symbol = ProjectMarkerSymbols.Create(Recloser, "  Recloser  ", outline);

        symbol.Id.Should().Be(Recloser);
        symbol.Name.Should().Be("Recloser");
        symbol.Outline.Should().Be(outline.Outline);
        symbol.Version.Should().Be(SvgPathOutline.VersionOf(outline.Outline!)).And.MatchRegex("^[0-9a-f]{16}$");
        symbol.Anchor.Should().BeNull();
        ProjectMarkerSymbols.IsDrawable(symbol.Outline).Should().BeTrue();
    }

    [Fact]
    public void Create_ALongName_IsCutToTheMaximum()
    {
        var symbol = ProjectMarkerSymbols.Create(Recloser, new string('n', 200), SvgPathOutline.Parse(Square));

        symbol.Name.Should().HaveLength(ProjectMarkerSymbol.MaxNameLength);
    }

    [Fact]
    public void Create_ANullName_IsEmpty() =>
        ProjectMarkerSymbols.Create(Recloser, null!, SvgPathOutline.Parse(Square)).Name.Should().BeEmpty();

    [Theory]
    [InlineData(null, null)]
    [InlineData(MarkerSymbolAnchor.Center, null)]
    [InlineData(MarkerSymbolAnchor.Bottom, MarkerSymbolAnchor.Bottom)]
    public void Create_TheCentreAnchorIsStoredAsNull(MarkerSymbolAnchor? anchor, MarkerSymbolAnchor? stored) =>
        ProjectMarkerSymbols.Create(Recloser, "pin", SvgPathOutline.Parse(Square), anchor).Anchor.Should().Be(stored);

    [Fact]
    public void Create_ARefusedOutline_Throws_WithItsMessage()
    {
        var refused = SvgPathOutline.Parse("M 0 0 Z");

        FluentActions.Invoking(() => ProjectMarkerSymbols.Create(Recloser, "x", refused))
            .Should().Throw<ArgumentException>().WithMessage("*no area*").Which.ParamName.Should().Be("outline");
    }

    [Fact]
    public void Create_NoOutline_Throws() =>
        FluentActions.Invoking(() => ProjectMarkerSymbols.Create(Recloser, "x", null!)).Should().Throw<ArgumentNullException>();

    [Fact]
    public void Create_AnEditedOutline_IsANewVersion_TheSameOutlineTheSameVersion()
    {
        var first = ProjectMarkerSymbols.Create(Recloser, "a", SvgPathOutline.Parse("M 0 0 L 10 0 L 5 10 Z"));
        var renamed = ProjectMarkerSymbols.Create(Recloser, "b", SvgPathOutline.Parse("M 0 0 L 10 0 L 5 10 Z"));
        var edited = ProjectMarkerSymbols.Create(Recloser, "a", SvgPathOutline.Parse("M 0 0 L 10 0 L 4 10 Z"));

        renamed.Version.Should().Be(first.Version, "a rename keeps the image");
        edited.Version.Should().NotBe(first.Version, "a new outline is a new image");
    }

    // ── UsesOf / Uses ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Uses_OnlyACustomShapeNamingTheId()
    {
        ProjectMarkerSymbols.Uses(Custom(Recloser), Recloser).Should().BeTrue();
        ProjectMarkerSymbols.Uses(Custom(Switch), Recloser).Should().BeFalse();
        ProjectMarkerSymbols.Uses(null, Recloser).Should().BeFalse();
        ProjectMarkerSymbols.Uses(new ProjectStyleOverride { MarkerSymbolId = Recloser }, Recloser).Should().BeFalse("no shape set: inherits");
        ProjectMarkerSymbols.Uses(new ProjectStyleOverride { MarkerShape = MarkerShape.Square, MarkerSymbolId = Recloser }, Recloser).Should().BeFalse();
        ProjectMarkerSymbols.Uses(new ProjectStyleOverride { MarkerShape = MarkerShape.Custom }, Recloser).Should().BeFalse();
    }

    [Fact]
    public void UsesOf_CountsTypeAndRuleOverridesOfEveryTenant()
    {
        var scope = new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride { LayerId = Guid.NewGuid(), Style = Custom(Recloser) },
                new ProjectLayerOverride { TenantDomain = "cemar.local", LayerId = Guid.NewGuid(), Style = Custom(Recloser) },
                new ProjectLayerOverride { LayerId = Guid.NewGuid(), Style = Custom(Switch) },
                new ProjectLayerOverride { LayerId = Guid.NewGuid(), Style = null },
                new ProjectLayerOverride { LayerId = Guid.NewGuid(), Style = new ProjectStyleOverride { MarkerShape = MarkerShape.Star, MarkerSymbolId = Recloser } },
            ],
            RuleOverrides =
            [
                new ProjectRuleOverride { AssetTypeId = Guid.NewGuid(), RuleId = Guid.NewGuid(), StyleOverride = Custom(Recloser) },
                new ProjectRuleOverride { TenantDomain = "coelba.local", AssetTypeId = Guid.NewGuid(), RuleId = Guid.NewGuid(), StyleOverride = null },
            ],
        };

        ProjectMarkerSymbols.UsesOf(scope, Recloser).Should().Be(3);
        ProjectMarkerSymbols.UsesOf(scope, Switch).Should().Be(1);
        ProjectMarkerSymbols.UsesOf(scope, Guid.NewGuid()).Should().Be(0);
        ProjectMarkerSymbols.UsesOf(null, Recloser).Should().Be(0);
    }

    // ── JSON ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void LayerScope_ANullOrAbsentLibrary_ReadsAsEmpty()
    {
        JsonSerializer.Deserialize<ProjectLayerScope>("""{"markerSymbols":null}""", CamelCase)!.MarkerSymbols.Should().NotBeNull().And.BeEmpty();
        JsonSerializer.Deserialize<ProjectLayerScope>("{}", CamelCase)!.MarkerSymbols.Should().NotBeNull().And.BeEmpty();
        new ProjectLayerScope().MarkerSymbols.Should().NotBeNull().And.BeEmpty();
        new ProjectLayerScope { MarkerSymbols = null! }.MarkerSymbols.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void LayerScope_TheLibraryRoundTrips_AnchorAsALowerCaseName()
    {
        var scope = new ProjectLayerScope
        {
            MarkerSymbols =
            [
                ProjectMarkerSymbols.Create(Recloser, "Recloser", SvgPathOutline.Parse("M 0 0 H 10 V 10 H 0 Z M 3 3 H 7 V 7 H 3 Z")),
                ProjectMarkerSymbols.Create(Switch, "Pin", SvgPathOutline.Parse("M 0 0 L 10 0 L 5 10 Z"), MarkerSymbolAnchor.Bottom),
            ],
            Overrides = [new ProjectLayerOverride { LayerId = Guid.NewGuid(), Style = Custom(Recloser) }],
        };

        var json = JsonSerializer.Serialize(scope, CamelCase);
        var restored = JsonSerializer.Deserialize<ProjectLayerScope>(json, CamelCase)!;

        json.Should().Contain("\"anchor\":\"bottom\"").And.Contain("\"markerShape\":\"custom\"").And.Contain($"\"markerSymbolId\":\"{Recloser}\"");
        restored.Should().BeEquivalentTo(scope, o => o.WithStrictOrdering());
    }

    [Theory]
    [InlineData("\"center\"", MarkerSymbolAnchor.Center)]
    [InlineData("\"bottom\"", MarkerSymbolAnchor.Bottom)]
    public void Anchor_ReadsItsLowerCaseName(string json, MarkerSymbolAnchor anchor)
    {
        JsonSerializer.Deserialize<MarkerSymbolAnchor>(json).Should().Be(anchor);
        JsonSerializer.Serialize(anchor).Should().Be(json);
    }
}
