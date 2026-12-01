using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-506 — <see cref="LayerScopeWorkspace"/>'s live preview: <see cref="LayerScopeWorkspace.SetPreview"/> makes
/// <see cref="LayerScopeWorkspace.Effective"/> the preview without applying it (nothing dirty, nothing ephemeral),
/// <see cref="LayerScopeWorkspace.ClearPreview"/> drops it, <see cref="LayerScopeWorkspace.Apply"/> drops it silently, and a
/// Project opening or closing drops it.
/// </summary>
public sealed class LayerScopeWorkspacePreviewTests
{
    private readonly FakeLegendProjectSession _session = new();

    private static ProjectLayerScope AScope() =>
        new() { Overrides = [new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = false }] };

    private static Project General(ProjectLayerScope? scope = null) =>
        new() { Id = Guid.NewGuid(), Kind = ProjectKind.General, Name = "General", LayerScope = scope };

    [Fact]
    public void NoPreview_EffectiveIsCurrent()
    {
        var scope = AScope();
        _session.Open(General(scope));
        using var sut = new LayerScopeWorkspace(_session);

        sut.Preview.Should().BeNull();
        sut.Effective.Should().BeSameAs(scope);
    }

    [Fact]
    public void SetPreview_IsDrawnInsteadOfCurrent_WithoutApplyingIt()
    {
        var projectScope = AScope();
        _session.Open(General(projectScope));
        using var sut = new LayerScopeWorkspace(_session);
        var raised = 0;
        var ephemeralRaised = 0;
        sut.PreviewChanged += (_, _) => raised++;
        sut.EphemeralChanged += (_, _) => ephemeralRaised++;
        var preview = AScope();

        sut.SetPreview(preview);

        sut.Preview.Should().BeSameAs(preview);
        sut.Effective.Should().BeSameAs(preview);
        sut.Current.Should().BeSameAs(projectScope);
        raised.Should().Be(1);
        ephemeralRaised.Should().Be(0);
        _session.IsDirty.Should().BeFalse("a preview never marks the Project dirty");
        _session.LayerScopeWrites.Should().BeEmpty();
    }

    [Fact]
    public void SetPreview_WithoutAProject_IsNotEphemeral()
    {
        using var sut = new LayerScopeWorkspace(_session);

        sut.SetPreview(AScope());

        sut.Ephemeral.Should().BeNull();
        sut.Current.Should().BeNull();
        sut.Effective.Should().NotBeNull();
    }

    [Fact]
    public void SetPreview_Null_Throws()
    {
        using var sut = new LayerScopeWorkspace(_session);

        var act = () => sut.SetPreview(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void ClearPreview_DropsIt_RaisingOnce_ThenDoesNothing()
    {
        using var sut = new LayerScopeWorkspace(_session);
        sut.SetPreview(AScope());
        var raised = 0;
        sut.PreviewChanged += (_, _) => raised++;

        sut.ClearPreview();
        sut.ClearPreview();

        sut.Preview.Should().BeNull();
        sut.Effective.Should().BeNull();
        raised.Should().Be(1);
    }

    [Fact]
    public void Apply_DropsThePreviewSilently_TheAppliedScopeIsDrawn()
    {
        _session.Open(General());
        using var sut = new LayerScopeWorkspace(_session);
        sut.SetPreview(AScope());
        var raised = 0;
        sut.PreviewChanged += (_, _) => raised++;
        var applied = AScope();

        sut.Apply(applied);

        sut.Preview.Should().BeNull();
        sut.Effective.Should().BeSameAs(applied);
        raised.Should().Be(0, "the applied change itself makes the map redraw");
        _session.LayerScopeWrites.Should().Equal(applied);
    }

    [Fact]
    public void Apply_WithoutAProject_DropsThePreview_AndKeepsTheScopeEphemeral()
    {
        using var sut = new LayerScopeWorkspace(_session);
        sut.SetPreview(AScope());
        var applied = AScope();

        sut.Apply(applied);

        sut.Preview.Should().BeNull();
        sut.Ephemeral.Should().BeSameAs(applied);
        sut.Effective.Should().BeSameAs(applied);
    }

    [Fact]
    public void AProjectOpeningOrClosing_DropsThePreview()
    {
        using var sut = new LayerScopeWorkspace(_session);
        var raised = 0;
        sut.PreviewChanged += (_, _) => raised++;

        sut.SetPreview(AScope());
        _session.Open(General());
        sut.Preview.Should().BeNull();

        sut.SetPreview(AScope());
        _session.Close();
        sut.Preview.Should().BeNull();

        raised.Should().Be(4);
    }
}
