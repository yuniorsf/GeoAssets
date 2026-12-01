using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-504 — <see cref="LayerScopeWorkspace"/> over the real <see cref="BlazorProjectSessionService"/>: a legend edit with a
/// Project open dirties the session and is saved; "Reset to base" on a User fork inherits the parent's scope again; an
/// ephemeral scope is dropped when a Project opens.
/// </summary>
public partial class BlazorProjectSessionServiceTests
{
    [Fact]
    public async Task Workspace_ApplyWithAProjectOpen_DirtiesTheSession_AndSaveSendsTheScope()
    {
        var general = GeneralProject();
        var client = new FakeProjectClient(general);
        var sut = BuildSut(client, new ProviderPool(), out _);
        using var workspace = new LayerScopeWorkspace(sut);
        await sut.OpenAsync(general.Id);
        var typeId = Guid.NewGuid();

        workspace.Apply(LayerScopeEdits.SetAssetTypeVisible(workspace.Current, "coelba.local", typeId, visible: false));

        sut.IsDirty.Should().BeTrue();
        workspace.Current!.Overrides.Should().ContainSingle(o => o.LayerId == typeId && !o.Visible && string.Equals(o.TenantDomain, "coelba.local", StringComparison.Ordinal));
        workspace.Ephemeral.Should().BeNull();

        await sut.SaveAsync();

        (await client.GetByIdAsync(general.Id))!.LayerScope!.Overrides.Should().ContainSingle(o => o.LayerId == typeId && !o.Visible);
    }

    [Fact]
    public async Task Workspace_ResetToBase_OnAForkOwningItsScope_InheritsTheParentsAgain()
    {
        var (general, fork) = ParentWithForkOwningItsLayerScope();
        var sut = BuildSut(new FakeProjectClient(general, fork), new ProviderPool(), out _);
        using var workspace = new LayerScopeWorkspace(sut);
        await sut.OpenAsync(fork.Id);
        workspace.CanResetToBase.Should().BeTrue();

        workspace.ResetToBase();

        workspace.CanResetToBase.Should().BeFalse();
        workspace.Current.Should().BeEquivalentTo(general.LayerScope);
        sut.IsDirty.Should().BeTrue();
    }

    [Fact]
    public async Task Workspace_ForkInheritingItsParentsScope_CannotResetToBase()
    {
        var general = GeneralProject();
        general.LayerScope = V2LayerScope("coelba.local");
        var fork = UserProjectAllScopesNull(general.Id);
        var sut = BuildSut(new FakeProjectClient(general, fork), new ProviderPool(), out _);
        using var workspace = new LayerScopeWorkspace(sut);
        await sut.OpenAsync(fork.Id);

        workspace.CanResetToBase.Should().BeFalse();
        workspace.Current.Should().BeEquivalentTo(general.LayerScope);
    }

    [Fact]
    public async Task Workspace_EphemeralScope_IsDroppedWhenAProjectOpens()
    {
        var general = GeneralProject();
        var sut = BuildSut(new FakeProjectClient(general), new ProviderPool(), out _);
        using var workspace = new LayerScopeWorkspace(sut);
        workspace.Apply(LayerScopeEdits.SetAssetTypeVisible(null, null, Guid.NewGuid(), visible: false));
        workspace.Ephemeral.Should().NotBeNull();
        var changes = 0;
        workspace.EphemeralChanged += (_, _) => changes++;

        await sut.OpenAsync(general.Id);

        workspace.Ephemeral.Should().BeNull();
        workspace.IsProjectOpen.Should().BeTrue();
        changes.Should().Be(1);
        sut.IsDirty.Should().BeFalse("the ephemeral scope is not written into the opened Project");
    }
}
