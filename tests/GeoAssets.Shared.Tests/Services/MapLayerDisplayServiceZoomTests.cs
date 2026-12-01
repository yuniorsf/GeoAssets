using FluentAssertions;
using GeoAssets.Shared.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-506 — <see cref="MapLayerDisplayService.NoteZoom"/>/<see cref="MapLayerDisplayService.CurrentZoom"/>: the zoom each
/// map's view last settled on (what the style drawer's scale tab shows), per map, dropped by <c>Forget</c>.
/// </summary>
public sealed class MapLayerDisplayServiceZoomTests
{
    private readonly MapLayerDisplayService _sut = new(new RecordingMapInterop(), NullLogger<MapLayerDisplayService>.Instance);

    [Fact]
    public void CurrentZoom_BeforeAny_IsNull()
    {
        _sut.CurrentZoom("map1").Should().BeNull();
    }

    [Fact]
    public void NoteZoom_IsRemembered_LastOneWins_PerMap()
    {
        _sut.NoteZoom("map1", 12);
        _sut.NoteZoom("map1", 15);
        _sut.NoteZoom("map2", 3);

        _sut.CurrentZoom("map1").Should().Be(15);
        _sut.CurrentZoom("map2").Should().Be(3);
        _sut.CurrentZoom("MAP1").Should().BeNull("map ids are ordinal");
    }

    [Fact]
    public void Forget_DropsTheZoom()
    {
        _sut.NoteZoom("map1", 9);

        _sut.Forget("map1");

        _sut.CurrentZoom("map1").Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void NoteZoom_BlankDivId_Throws(string divId)
    {
        var act = () => _sut.NoteZoom(divId, 5);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void NoteZoom_NullDivId_Throws()
    {
        var act = () => _sut.NoteZoom(null!, 5);

        act.Should().Throw<ArgumentNullException>();
    }
}
