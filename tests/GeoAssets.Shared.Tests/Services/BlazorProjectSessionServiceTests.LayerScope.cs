using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Shared.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// Project schema v2 LayerScope in <see cref="BlazorProjectSessionService"/> (XD01-501):
/// <see cref="IProjectSessionService.ResetLayerScope"/> and the deep copy that lets SaveAsync see an in-place edit of a
/// nested entry (style overrides, classification classes, labels).
/// </summary>
public partial class BlazorProjectSessionServiceTests
{
    private sealed class NullStorageService : IStorageService
    {
        public Task<GeoFeatureCollection> LoadAsync(string key = "default", CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveAsync(GeoFeatureCollection collection, string key = "default", CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GeoFeatureCollection> ImportFromStringAsync(string geoJson, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> ExportToStringAsync(GeoFeatureCollection collection, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> PickImportFileAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveExportFileAsync(string geoJson, string suggestedName = "export.geojson", CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveExportBinaryFileAsync(byte[] content, string suggestedName, string mimeType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> GetStringAsync(string key, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task SetStringAsync(string key, string value, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static ProjectLayerScope V2LayerScope(string tenantDomain) => new()
    {
        Overrides =
        [
            new ProjectLayerOverride
            {
                TenantDomain = tenantDomain, LayerId = Guid.NewGuid(), Visible = true, SortOrder = 1,
                Style = new ProjectStyleOverride { Color = "#111111", Weight = 2 },
            },
        ],
        RuleOverrides =
        [
            new ProjectRuleOverride
            {
                TenantDomain = tenantDomain, AssetTypeId = Guid.NewGuid(), RuleId = Guid.NewGuid(),
                StyleOverride = new ProjectStyleOverride { FillColor = "#222222" },
            },
        ],
        Classifications =
        [
            new ProjectClassificationScheme
            {
                TenantDomain = tenantDomain, AssetTypeId = Guid.NewGuid(), FieldName = "material",
                Method = ProjectClassificationMethod.UniqueValues,
                Classes = [new ProjectClassificationClass { Value = "wood", Label = "Wood", Color = "#df8e1d" }],
            },
        ],
        Labels = [new ProjectLabelConfig { TenantDomain = tenantDomain, AssetTypeId = Guid.NewGuid(), Enabled = true, TextField = "code" }],
    };

    private static (Project General, Project Fork) ParentWithForkOwningItsLayerScope()
    {
        var general = GeneralProject();
        general.LayerScope = V2LayerScope("coelba.local");
        var fork = UserProjectAllScopesNull(general.Id);
        fork.LayerScope = V2LayerScope("cemig.local");
        return (general, fork);
    }

    // ── ResetLayerScope ──────────────────────────────────────────────────────

    [Fact]
    public async Task ResetLayerScope_UserFork_InheritsTheParentsScopeAndMarksDirty()
    {
        var (general, fork) = ParentWithForkOwningItsLayerScope();
        var sut = BuildSut(new FakeProjectClient(general, fork), new ProviderPool(), out _);
        await sut.OpenAsync(fork.Id);
        var dirtyChanged = false;
        sut.DirtyChanged += (_, _) => dirtyChanged = true;

        sut.ResetLayerScope();

        sut.RawCurrent!.LayerScope.Should().BeNull();
        sut.Current!.LayerScope.Should().BeEquivalentTo(general.LayerScope);
        sut.IsDirty.Should().BeTrue();
        dirtyChanged.Should().BeTrue();
    }

    [Fact]
    public async Task ResetLayerScope_ThenSaveAsync_SendsANullLayerScopeOnly()
    {
        var (general, fork) = ParentWithForkOwningItsLayerScope();
        var client = new FakeProjectClient(general, fork);
        var sut = BuildSut(client, new ProviderPool(), out _);
        await sut.OpenAsync(fork.Id);

        sut.ResetLayerScope();
        await sut.SaveAsync();

        client.Calls.Should().ContainSingle().Which.Should().Be(("layers", fork.Id));
        client.LayerScopeUpdates.Should().ContainSingle().Which.Should().BeNull();
        (await client.GetByIdAsync(fork.Id))!.LayerScope.Should().BeNull();
        sut.IsDirty.Should().BeFalse();
        sut.RawCurrent!.LayerScope.Should().BeNull();
        sut.Current!.LayerScope.Should().BeEquivalentTo(general.LayerScope);
    }

    [Fact]
    public async Task ResetLayerScope_GeneralProject_ThrowsAndChangesNothing()
    {
        var general = GeneralProject();
        general.LayerScope = V2LayerScope("coelba.local");
        var sut = BuildSut(new FakeProjectClient(general), new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);

        var act = () => sut.ResetLayerScope();

        act.Should().Throw<InvalidOperationException>();
        sut.IsDirty.Should().BeFalse();
        sut.RawCurrent!.LayerScope.Should().BeEquivalentTo(general.LayerScope);
        sut.Current!.LayerScope.Should().BeEquivalentTo(general.LayerScope);
    }

    [Fact]
    public void ResetLayerScope_NoProjectOpen_Throws()
    {
        var sut = BuildSut(new FakeProjectClient(), new ProviderPool(), out _);

        var act = () => sut.ResetLayerScope();

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task ResetLayerScope_AfterClose_Throws()
    {
        var (general, fork) = ParentWithForkOwningItsLayerScope();
        var sut = BuildSut(new FakeProjectClient(general, fork), new ProviderPool(), out _);
        await sut.OpenAsync(fork.Id);
        await sut.CloseAsync();

        var act = () => sut.ResetLayerScope();

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task ResetLayerScope_AfterSetLayerScopeOnAnInheritingFork_SaveMakesNoClientCall()
    {
        // The fork inherited (null) when opened; overriding then resetting lands back on the baseline.
        var general = GeneralProject();
        general.LayerScope = V2LayerScope("coelba.local");
        var fork = UserProjectAllScopesNull(general.Id);
        var client = new FakeProjectClient(general, fork);
        var sut = BuildSut(client, new ProviderPool(), out _);
        await sut.OpenAsync(fork.Id);

        sut.SetLayerScope(V2LayerScope("cemig.local"));
        sut.ResetLayerScope();
        await sut.SaveAsync();

        client.Calls.Should().BeEmpty();
        sut.IsDirty.Should().BeFalse();
        sut.Current!.LayerScope.Should().BeEquivalentTo(general.LayerScope);
    }

    [Fact]
    public async Task ResetLayerScope_ThenDiscardChanges_RestoresTheForksOwnScope()
    {
        var (general, fork) = ParentWithForkOwningItsLayerScope();
        var sut = BuildSut(new FakeProjectClient(general, fork), new ProviderPool(), out _);
        await sut.OpenAsync(fork.Id);

        sut.ResetLayerScope();
        await sut.DiscardChangesAsync();

        sut.IsDirty.Should().BeFalse();
        sut.RawCurrent!.LayerScope.Should().BeEquivalentTo(fork.LayerScope);
        sut.Current!.LayerScope.Should().BeEquivalentTo(fork.LayerScope);
    }

    // ── Deep copy: in-place edits of nested v2 entries are saved ─────────────

    public static TheoryData<string> NestedEdits() =>
        ["layerStyleColor", "ruleStyleFill", "classificationClassVisible", "labelFontSize", "layerSelectable"];

    private static void ApplyNestedEdit(ProjectLayerScope scope, string edit)
    {
        switch (edit)
        {
            case "layerStyleColor": scope.Overrides[0].Style!.Color = "#abcdef"; break;
            case "ruleStyleFill": scope.RuleOverrides[0].StyleOverride!.FillColor = "#abcdef"; break;
            case "classificationClassVisible": scope.Classifications[0].Classes[0].Visible = false; break;
            case "labelFontSize": scope.Labels[0].FontSize = 20; break;
            case "layerSelectable": scope.Overrides[0].Selectable = false; break;
            default: throw new ArgumentOutOfRangeException(nameof(edit), edit, null);
        }
    }

    [Theory]
    [MemberData(nameof(NestedEdits))]
    public async Task SaveAsync_InPlaceEditOfANestedEntryThenSetLayerScope_IsSaved(string edit)
    {
        var general = GeneralProject();
        general.LayerScope = V2LayerScope("coelba.local");
        var client = new FakeProjectClient(general);
        var sut = BuildSut(client, new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);

        var scope = sut.Current!.LayerScope!;
        ApplyNestedEdit(scope, edit);
        sut.SetLayerScope(scope);
        await sut.SaveAsync();

        client.Calls.Should().ContainSingle().Which.Should().Be(("layers", general.Id));
        var expected = V2LayerScope("coelba.local");
        ApplyNestedEdit(expected, edit);
        client.LayerScopeUpdates.Single().Should().BeEquivalentTo(expected, o => o
            .Excluding(s => s.Overrides[0].LayerId)
            .Excluding(s => s.RuleOverrides[0].AssetTypeId).Excluding(s => s.RuleOverrides[0].RuleId)
            .Excluding(s => s.Classifications[0].AssetTypeId).Excluding(s => s.Labels[0].AssetTypeId));
    }

    [Fact]
    public async Task SaveAsync_InPlaceEditOfTheRawCopysNestedStyleOnAUserFork_IsSaved()
    {
        var (general, fork) = ParentWithForkOwningItsLayerScope();
        var client = new FakeProjectClient(general, fork);
        var sut = BuildSut(client, new ProviderPool(), out _);
        await sut.OpenAsync(fork.Id);

        var scope = sut.RawCurrent!.LayerScope!;
        scope.Overrides[0].Style!.Color = "#abcdef";
        sut.SetLayerScope(scope);
        await sut.SaveAsync();

        client.LayerScopeUpdates.Should().ContainSingle().Which!.Overrides[0].Style!.Color.Should().Be("#abcdef");
        (await client.GetByIdAsync(fork.Id))!.LayerScope!.Overrides[0].Style!.Color.Should().Be("#abcdef");
    }

    [Fact]
    public async Task SaveAsync_EditOfTheScopeAfterSetLayerScope_IsSaved()
    {
        var general = GeneralProject();
        var client = new FakeProjectClient(general);
        var sut = BuildSut(client, new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);
        var scope = V2LayerScope("coelba.local");

        sut.SetLayerScope(scope);
        scope.Overrides[0].Style!.Color = "#abcdef";
        await sut.SaveAsync();

        client.LayerScopeUpdates.Should().ContainSingle().Which!.Overrides[0].Style!.Color.Should().Be("#abcdef");
    }

    [Fact]
    public async Task SaveAsync_UntouchedV2LayerScope_MakesNoClientCall()
    {
        var general = GeneralProject();
        general.LayerScope = V2LayerScope("coelba.local");
        var client = new FakeProjectClient(general);
        var sut = BuildSut(client, new ProviderPool(), out _);
        await sut.OpenAsync(general.Id);

        await sut.SaveAsync();

        client.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task OpenAsync_V2LayerScope_SessionCopiesKeepEveryV2Field()
    {
        var general = GeneralProject();
        general.LayerScope = V2LayerScope("coelba.local");
        var sut = BuildSut(new FakeProjectClient(general), new ProviderPool(), out _);

        await sut.OpenAsync(general.Id);

        sut.Current!.LayerScope.Should().BeEquivalentTo(general.LayerScope, o => o.WithStrictOrdering());
        sut.RawCurrent!.LayerScope.Should().BeEquivalentTo(general.LayerScope, o => o.WithStrictOrdering());
    }

    // ── Autosave after ResetLayerScope ───────────────────────────────────────

    [Fact]
    public async Task Autosave_NextTickAfterResetLayerScope_SavesTheNullLayerScope()
    {
        var (general, fork) = ParentWithForkOwningItsLayerScope();
        var client = new FakeProjectClient(general, fork);
        var sut = BuildSut(client, new ProviderPool(), out _);
        await sut.OpenAsync(fork.Id);
        var timeProvider = new FakeTimeProvider();
        await using var autosave = new ProjectAutosaveService(
            sut, new NullStorageService(), timeProvider, NullLogger<ProjectAutosaveService>.Instance);
        await autosave.InitAsync();
        var succeeded = false;
        autosave.AutosaveSucceeded += (_, _) => succeeded = true;

        sut.ResetLayerScope();
        timeProvider.Advance(TimeSpan.FromMinutes(9));
        await Task.Delay(50);
        client.Calls.Should().BeEmpty("the interval has not elapsed yet");
        timeProvider.Advance(TimeSpan.FromMinutes(1));
        await Task.Delay(50);

        client.Calls.Should().ContainSingle().Which.Should().Be(("layers", fork.Id));
        client.LayerScopeUpdates.Should().ContainSingle().Which.Should().BeNull();
        succeeded.Should().BeTrue();
        sut.IsDirty.Should().BeFalse();
    }
}
