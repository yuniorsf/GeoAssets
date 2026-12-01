using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-504 — <see cref="LayerScopeWorkspace"/>: with a Project open the scope is the session's (<c>SetLayerScope</c>),
/// with none it is ephemeral (kept and announced by <c>EphemeralChanged</c>), dropped when a Project opens; "Reset to base"
/// applies only to a User fork that owns its LayerScope.
/// </summary>
public sealed class LayerScopeWorkspaceTests
{
    private readonly FakeLegendProjectSession _session = new();

    private static Project General(ProjectLayerScope? scope = null) =>
        new() { Id = Guid.NewGuid(), Kind = ProjectKind.General, Name = "General", LayerScope = scope };

    private static Project Fork(ProjectLayerScope? scope = null) =>
        new() { Id = Guid.NewGuid(), Kind = ProjectKind.User, Name = "Fork", ParentProjectId = Guid.NewGuid(), LayerScope = scope };

    private static ProjectLayerScope AScope() =>
        new() { Overrides = [new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = false, Selectable = true }] };

    [Fact]
    public void Ctor_NullSession_Throws()
    {
        var act = () => new LayerScopeWorkspace(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void NoProject_NothingApplied_CurrentIsNull()
    {
        using var sut = new LayerScopeWorkspace(_session);

        sut.IsProjectOpen.Should().BeFalse();
        sut.Current.Should().BeNull();
        sut.Ephemeral.Should().BeNull();
        sut.CanResetToBase.Should().BeFalse();
    }

    [Fact]
    public void Apply_NoProject_KeepsTheScopeEphemeral_AndRaisesEphemeralChanged()
    {
        using var sut = new LayerScopeWorkspace(_session);
        var raised = 0;
        sut.EphemeralChanged += (_, _) => raised++;
        var scope = AScope();

        sut.Apply(scope);

        sut.Ephemeral.Should().BeSameAs(scope);
        sut.Current.Should().BeSameAs(scope);
        raised.Should().Be(1);
        _session.LayerScopeWrites.Should().BeEmpty();
    }

    [Fact]
    public void Apply_ProjectOpen_SetsTheSessionsScope_AndRaisesNoEphemeralChange()
    {
        using var sut = new LayerScopeWorkspace(_session);
        _session.Open(General());
        var raised = 0;
        sut.EphemeralChanged += (_, _) => raised++;
        var scope = AScope();

        sut.Apply(scope);

        sut.IsProjectOpen.Should().BeTrue();
        _session.LayerScopeWrites.Should().ContainSingle().Which.Should().BeSameAs(scope);
        _session.IsDirty.Should().BeTrue();
        sut.Current.Should().BeSameAs(scope);
        sut.Ephemeral.Should().BeNull();
        raised.Should().Be(0);
    }

    [Fact]
    public void Current_ProjectOpen_IsTheProjectsScope()
    {
        var projectScope = AScope();
        _session.Open(General(projectScope));
        using var sut = new LayerScopeWorkspace(_session);

        sut.Current.Should().BeSameAs(projectScope);
    }

    [Fact]
    public void Apply_Null_Throws()
    {
        using var sut = new LayerScopeWorkspace(_session);

        var act = () => sut.Apply(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void OpeningAProject_DropsTheEphemeralScope_AndRaisesEphemeralChanged()
    {
        using var sut = new LayerScopeWorkspace(_session);
        sut.Apply(AScope());
        var raised = 0;
        sut.EphemeralChanged += (_, _) => raised++;
        var projectScope = AScope();

        _session.Open(General(projectScope));

        sut.Ephemeral.Should().BeNull();
        sut.Current.Should().BeSameAs(projectScope);
        raised.Should().Be(1);
    }

    [Fact]
    public void ClosingAProject_KeepsNoEphemeralScope_AndRaisesNothing()
    {
        _session.Open(General(AScope()));
        using var sut = new LayerScopeWorkspace(_session);
        var raised = 0;
        sut.EphemeralChanged += (_, _) => raised++;

        _session.Close();

        sut.IsProjectOpen.Should().BeFalse();
        sut.Current.Should().BeNull();
        raised.Should().Be(0);
    }

    [Fact]
    public void ClearEphemeral_DropsIt_OnlyRaisingWhenThereWasOne()
    {
        using var sut = new LayerScopeWorkspace(_session);
        var raised = 0;
        sut.EphemeralChanged += (_, _) => raised++;

        sut.ClearEphemeral();
        raised.Should().Be(0);

        sut.Apply(AScope());
        sut.ClearEphemeral();

        sut.Ephemeral.Should().BeNull();
        raised.Should().Be(2);
    }

    [Fact]
    public void CanResetToBase_UserForkOwningItsScope_IsTrue()
    {
        using var sut = new LayerScopeWorkspace(_session);

        _session.Open(Fork(AScope()), Fork(AScope()));

        sut.CanResetToBase.Should().BeTrue();
    }

    [Fact]
    public void CanResetToBase_UserForkInheritingItsParentsScope_IsFalse()
    {
        using var sut = new LayerScopeWorkspace(_session);

        _session.Open(Fork(AScope()), Fork(scope: null));

        sut.CanResetToBase.Should().BeFalse("the merged Current has the parent's scope, the raw fork none");
    }

    [Fact]
    public void CanResetToBase_GeneralProject_IsFalse()
    {
        using var sut = new LayerScopeWorkspace(_session);

        _session.Open(General(AScope()));

        sut.CanResetToBase.Should().BeFalse();
    }

    [Fact]
    public void ResetToBase_Allowed_ResetsTheSessionsScope()
    {
        using var sut = new LayerScopeWorkspace(_session);
        _session.Open(Fork(AScope()), Fork(AScope()));

        sut.ResetToBase();

        _session.ResetLayerScopeCalls.Should().Be(1);
        sut.CanResetToBase.Should().BeFalse();
    }

    [Fact]
    public void ResetToBase_NotAllowed_DoesNothing()
    {
        using var sut = new LayerScopeWorkspace(_session);

        sut.ResetToBase();
        _session.Open(General(AScope()));
        sut.ResetToBase();
        _session.Open(Fork(AScope()), Fork(scope: null));
        sut.ResetToBase();

        _session.ResetLayerScopeCalls.Should().Be(0);
    }

    [Fact]
    public void Dispose_UnsubscribesFromTheSession()
    {
        var sut = new LayerScopeWorkspace(_session);
        _session.HasSubscribers.Should().BeTrue();

        sut.Dispose();

        _session.HasSubscribers.Should().BeFalse();
    }
}
