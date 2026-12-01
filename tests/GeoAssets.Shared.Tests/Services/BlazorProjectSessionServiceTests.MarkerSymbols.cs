using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;
using static GeoAssets.Shared.Tests.Services.CustomShapeFixtures;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-511 — a Project's marker shape library through <see cref="BlazorProjectSessionService"/>: a User fork without a scope
/// of its own draws its General's shapes (<see cref="ProjectResolver"/>), one with its own scope its own library; Save As
/// copies the library; <see cref="IProjectSessionService.ResetLayerScope"/> drops the fork's library for the General's;
/// a library edit is saved and reopens identical; Discard restores the saved one.
/// </summary>
public partial class BlazorProjectSessionServiceTests
{
    private static ProjectLayerScope LibraryScope(string? tenant, params ProjectMarkerSymbol[] symbols) => new()
    {
        Overrides = [new ProjectLayerOverride { TenantDomain = tenant, LayerId = Guid.NewGuid(), Visible = true, Style = Custom(symbols[0].Id) }],
        MarkerSymbols = [.. symbols],
    };

    [Fact]
    public async Task OpenAsync_UserForkWithoutItsOwnScope_DrawsTheGeneralsShapes()
    {
        var general = GeneralProject();
        general.LayerScope = LibraryScope(null, Recloser(), Pin());
        var fork = UserProjectAllScopesNull(general.Id);
        var sut = BuildSut(new FakeProjectClient(general, fork), new ProviderPool(), out _);

        await sut.OpenAsync(fork.Id);

        sut.RawCurrent!.LayerScope.Should().BeNull();
        sut.Current!.LayerScope!.MarkerSymbols.Should().BeEquivalentTo(general.LayerScope.MarkerSymbols, o => o.WithStrictOrdering());
        ProjectMarkerSymbols.UsesOf(sut.Current.LayerScope, RecloserId).Should().Be(1);
    }

    [Fact]
    public void Resolve_UserForkWithItsOwnScope_DrawsItsOwnLibrary_NotTheGenerals()
    {
        var general = GeneralProject();
        general.LayerScope = LibraryScope(null, Recloser());
        var fork = UserProjectAllScopesNull(general.Id);
        fork.LayerScope = LibraryScope(Cemar, Pin());

        var resolved = ProjectResolver.Resolve(fork, general);

        resolved.LayerScope!.MarkerSymbols.Select(s => s.Id).Should().Equal(PinId);
    }

    [Fact]
    public async Task SaveAsAsync_CopiesTheLibrary_IntoTheNewFork()
    {
        var general = GeneralProject();
        var client = new FakeProjectClient(general);
        var sut = BuildSut(client, new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);
        sut.SetLayerScope(LayerScopeEdits.UpsertMarkerSymbol(LibraryScope(null, Recloser()), Pin()));

        await sut.SaveAsAsync("Mine", string.Empty);

        sut.Current!.Id.Should().NotBe(general.Id);
        var stored = (await client.GetByIdAsync(sut.Current.Id))!;
        stored.LayerScope!.MarkerSymbols.Select(s => (s.Id, s.Name, s.Version, s.Anchor))
            .Should().Equal((RecloserId, "Recloser", Recloser().Version, null), (PinId, "Pin", Pin().Version, MarkerSymbolAnchor.Bottom));
        sut.Current.LayerScope!.MarkerSymbols.Should().HaveCount(2);
    }

    [Fact]
    public async Task ResetLayerScope_DropsTheForksLibrary_ForTheGenerals()
    {
        var general = GeneralProject();
        general.LayerScope = LibraryScope(null, Recloser());
        var fork = UserProjectAllScopesNull(general.Id);
        fork.LayerScope = LibraryScope(Cemar, Pin());
        var client = new FakeProjectClient(general, fork);
        var sut = BuildSut(client, new ProviderPool(), out _);
        await sut.OpenAsync(fork.Id);

        sut.ResetLayerScope();
        await sut.SaveAsync();

        sut.Current!.LayerScope!.MarkerSymbols.Select(s => s.Id).Should().Equal(RecloserId);
        (await client.GetByIdAsync(fork.Id))!.LayerScope.Should().BeNull("the fork's own library is gone");
    }

    [Fact]
    public async Task SaveAsync_ALibraryEdit_IsSavedAndReopensIdentical()
    {
        var general = GeneralProject();
        general.LayerScope = LibraryScope(null, Recloser());
        var client = new FakeProjectClient(general);
        var sut = BuildSut(client, new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);
        var edited = LayerScopeEdits.UpsertMarkerSymbol(sut.Current!.LayerScope, Pin());
        sut.SetLayerScope(edited);

        await sut.SaveAsync();
        var reopened = BuildSut(client, new ProviderPool(), out _);
        await reopened.OpenAsync(general.Id);

        sut.IsDirty.Should().BeFalse();
        client.LayerScopeUpdates.Should().ContainSingle();
        reopened.Current!.LayerScope.Should().BeEquivalentTo(edited, o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task SaveAsync_AnInPlaceRenameOfAShape_IsSeenAsAChange()
    {
        var general = GeneralProject();
        general.LayerScope = LibraryScope(null, Recloser());
        var client = new FakeProjectClient(general);
        var sut = BuildSut(client, new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);
        var scope = sut.Current!.LayerScope!;
        scope.MarkerSymbols[0].Name = "Religador";
        sut.SetLayerScope(scope);

        await sut.SaveAsync();

        client.Calls.Should().Contain(("layers", general.Id));
        (await client.GetByIdAsync(general.Id))!.LayerScope!.MarkerSymbols[0].Name.Should().Be("Religador");
    }

    [Fact]
    public async Task DiscardChangesAsync_RestoresTheSavedLibrary()
    {
        var general = GeneralProject();
        general.LayerScope = LibraryScope(null, Recloser());
        var sut = BuildSut(new FakeProjectClient(general), new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);
        sut.SetLayerScope(LayerScopeEdits.RemoveMarkerSymbol(sut.Current!.LayerScope, RecloserId));

        await sut.DiscardChangesAsync();

        sut.Current!.LayerScope!.MarkerSymbols.Should().ContainSingle().Which.Id.Should().Be(RecloserId);
        ProjectMarkerSymbols.UsesOf(sut.Current.LayerScope, RecloserId).Should().Be(1);
        sut.IsDirty.Should().BeFalse();
    }
}
