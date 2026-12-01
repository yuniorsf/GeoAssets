using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Shared.Services;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// <see cref="BlazorProjectSessionService"/>'s <c>LayerScopeChanged</c> (XD01-503): raised by Open, Discard, Close,
/// SetLayerScope and ResetLayerScope — each time with <c>Current</c> already holding the scope the map should apply — and
/// never by Save.
/// </summary>
public partial class BlazorProjectSessionServiceTests
{
    /// <summary>The <c>Current?.LayerScope</c> seen by each <c>LayerScopeChanged</c>, in order.</summary>
    private static List<ProjectLayerScope?> RecordLayerScopeChanges(BlazorProjectSessionService sut)
    {
        var seen = new List<ProjectLayerScope?>();
        sut.LayerScopeChanged += (_, _) => seen.Add(sut.Current?.LayerScope);
        return seen;
    }

    [Fact]
    public async Task LayerScopeChanged_OpenAsync_RaisedOnce_WithTheOpenedProjectsScope()
    {
        var general = GeneralProject();
        general.LayerScope = V2LayerScope("coelba.local");
        var sut = BuildSut(new FakeProjectClient(general), new ProviderPool(), out _);
        var seen = RecordLayerScopeChanges(sut);

        await sut.OpenAsync(general.Id);

        seen.Should().ContainSingle().Which.Should().BeEquivalentTo(general.LayerScope);
    }

    [Fact]
    public async Task LayerScopeChanged_OpenAsync_UserFork_CarriesTheInheritedScope()
    {
        var general = GeneralProject();
        general.LayerScope = V2LayerScope("coelba.local");
        var fork = UserProjectAllScopesNull(general.Id);
        var sut = BuildSut(new FakeProjectClient(general, fork), new ProviderPool(), out _);
        var seen = RecordLayerScopeChanges(sut);

        await sut.OpenAsync(fork.Id);

        seen.Should().ContainSingle().Which.Should().BeEquivalentTo(general.LayerScope);
    }

    [Fact]
    public async Task LayerScopeChanged_SetLayerScope_RaisedWithTheNewScope()
    {
        var general = GeneralProject();
        var sut = BuildSut(new FakeProjectClient(general), new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);
        var seen = RecordLayerScopeChanges(sut);
        var scope = V2LayerScope("cemig.local");

        sut.SetLayerScope(scope);

        seen.Should().ContainSingle().Which.Should().BeSameAs(scope);
    }

    [Fact]
    public async Task LayerScopeChanged_ResetLayerScope_RaisedWithTheParentsScope()
    {
        var (general, fork) = ParentWithForkOwningItsLayerScope();
        var sut = BuildSut(new FakeProjectClient(general, fork), new ProviderPool(), out _);
        await sut.OpenAsync(fork.Id);
        var seen = RecordLayerScopeChanges(sut);

        sut.ResetLayerScope();

        seen.Should().ContainSingle().Which.Should().BeEquivalentTo(general.LayerScope);
    }

    [Fact]
    public async Task LayerScopeChanged_DiscardChangesAsync_RaisedWithTheSavedScope()
    {
        var general = GeneralProject();
        general.LayerScope = V2LayerScope("coelba.local");
        var sut = BuildSut(new FakeProjectClient(general), new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);
        sut.SetLayerScope(V2LayerScope("cemig.local"));
        var seen = RecordLayerScopeChanges(sut);

        await sut.DiscardChangesAsync();

        seen.Should().ContainSingle().Which.Should().BeEquivalentTo(general.LayerScope);
    }

    [Fact]
    public async Task LayerScopeChanged_CloseAsync_RaisedWithNoScope()
    {
        var general = GeneralProject();
        general.LayerScope = V2LayerScope("coelba.local");
        var sut = BuildSut(new FakeProjectClient(general), new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);
        var seen = RecordLayerScopeChanges(sut);

        await sut.CloseAsync();

        seen.Should().ContainSingle().Which.Should().BeNull();
    }

    [Fact]
    public async Task LayerScopeChanged_SaveAsync_NotRaised()
    {
        var general = GeneralProject();
        var sut = BuildSut(new FakeProjectClient(general), new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);
        sut.SetLayerScope(V2LayerScope("coelba.local"));
        var seen = RecordLayerScopeChanges(sut);

        await sut.SaveAsync();

        sut.IsDirty.Should().BeFalse("the save went through");
        seen.Should().BeEmpty();
    }

    [Fact]
    public async Task LayerScopeChanged_NotRaised_ByOtherEdits_OrByARefusedReset()
    {
        var general = GeneralProject();
        var sut = BuildSut(new FakeProjectClient(general), new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);
        var seen = RecordLayerScopeChanges(sut);

        sut.SetAssetTypeScope(new ProjectAssetTypeScope());
        sut.SetViewState(new ProjectViewState { Lat = 1, Lon = 2, Zoom = 3 });
        var reset = () => sut.ResetLayerScope();

        reset.Should().Throw<InvalidOperationException>("a General Project has no parent scope");
        seen.Should().BeEmpty();
    }

    [Fact]
    public void LayerScopeChanged_SetLayerScope_NoProjectOpen_ThrowsWithoutRaising()
    {
        var sut = BuildSut(new FakeProjectClient(), new ProviderPool(), out _);
        var seen = RecordLayerScopeChanges(sut);

        var act = () => sut.SetLayerScope(new ProjectLayerScope());

        act.Should().Throw<InvalidOperationException>();
        seen.Should().BeEmpty();
    }
}
