using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Tests.Services.LayerLegend;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-513 — <see cref="MapSelectionSources.Plan"/>: one source per tenant the map shows (the kernel's and each silo's
/// open, enabled REST entries, merged by domain ignoring case), and per source the asset types a type-level override leaves
/// selectable and visible — every type (<c>null</c>) when none is left out, no source when none is left.
/// </summary>
public sealed class MapSelectionSourcesTests
{
    private const string Cemar = "cemar.local";
    private const string Coelba = "coelba.local";

    private static readonly AssetType Poles = new() { Id = Guid.Parse("00000000-0000-0000-0000-000000000004"), Name = "Poles" };
    private static readonly AssetType Lines = new() { Id = Guid.Parse("fd551c47-7a38-40e0-af03-63c9e93a5942"), Name = "Lines" };
    private static readonly AssetType Ducts = new() { Id = Guid.Parse("70f64a14-97c1-41c1-b454-335290e2b790"), Name = "Ducts" };

    private static ProviderEntry Remote(string? tenantDomain, int position, params AssetType[] assetTypes) => new()
    {
        Name = tenantDomain ?? "kernel",
        PluginId = "rest",
        Position = position,
        IsOpen = true,
        Provider = LegendRemoteProviderProxy.Create(new TestAssetProvider(), tenantDomain, assetTypes),
    };

    private static ProjectLayerScope Scope(params ProjectLayerOverride[] overrides) => new() { Overrides = [.. overrides] };

    [Fact]
    public void Plan_NullEntries_Throws()
    {
        var act = () => MapSelectionSources.Plan(null!, null);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Plan_OneSourcePerTenant_InPoolOrder_ASilosEntriesMergedIgnoringCase()
    {
        var entries = new[]
        {
            Remote(Coelba, 2, Poles),
            Remote(null, 0, Poles),
            Remote(Cemar, 1, Poles),
            Remote("COELBA.LOCAL", 3, Lines),
            Remote(null, 4, Lines),
        };

        MapSelectionSources.Plan(entries, null).Should().Equal(
            new MapSelectionSource(null, null),
            new MapSelectionSource(Cemar, null),
            new MapSelectionSource(Coelba, null));
    }

    [Fact]
    public void Plan_ClosedHiddenAndNonRemoteEntries_AreNoSource()
    {
        var closed = Remote(Cemar, 0, Poles);
        closed.IsOpen = false;
        var hidden = Remote(Coelba, 1, Poles);
        hidden.IsEnabled = false;
        var local = new ProviderEntry { Name = "local", IsOpen = true, Provider = new TestAssetProvider() };
        var wms = new ProviderEntry { Name = "wms", IsOpen = true, PluginId = "wms", Provider = new TestAssetProvider() };

        MapSelectionSources.Plan([closed, hidden, local, wms], null).Should().BeEmpty();
    }

    [Fact]
    public void Plan_AnOverrideOfAnotherTenant_OrOneThatLeavesEveryTypeSelectable_FiltersNothing()
    {
        var entries = new[] { Remote(null, 0, Poles, Lines), Remote(Cemar, 1, Poles, Lines) };
        var scope = Scope(
            new ProjectLayerOverride { TenantDomain = Coelba, LayerId = Poles.Id, Selectable = false },
            new ProjectLayerOverride { TenantDomain = Cemar, LayerId = Lines.Id, Selectable = true, Visible = true });

        MapSelectionSources.Plan(entries, scope).Should().OnlyContain(s => s.AssetTypeIds == null);
    }

    [Fact]
    public void Plan_UnselectableOrHiddenTypes_AreLeftOut_TheOthersKept_OrdinalSorted_AcrossTheSilosEntries()
    {
        var entries = new[] { Remote(Coelba, 0, Poles, Lines), Remote(Coelba, 1, Ducts, Poles) };
        var scope = Scope(
            new ProjectLayerOverride { TenantDomain = " Coelba.Local ", LayerId = Lines.Id, Selectable = false },
            new ProjectLayerOverride { TenantDomain = Coelba, LayerId = Ducts.Id, Visible = false });

        MapSelectionSources.Plan(entries, scope).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new MapSelectionSource(Coelba, [Poles.Id.ToString()]));
    }

    [Fact]
    public void Plan_TheKernelsOverrides_AreThoseWithNoTenant()
    {
        var entries = new[] { Remote(null, 0, Poles, Lines, Ducts), Remote(Cemar, 1, Poles, Lines) };
        var scope = Scope(new ProjectLayerOverride { TenantDomain = null, LayerId = Poles.Id, Selectable = false });

        var sources = MapSelectionSources.Plan(entries, scope);

        sources[0].AssetTypeIds.Should().Equal(new[] { Ducts.Id, Lines.Id }.Select(id => id.ToString()).Order(StringComparer.Ordinal));
        sources[1].AssetTypeIds.Should().BeNull();
    }

    [Fact]
    public void Plan_ATenantWithNoSelectableTypeLeft_IsNoSource()
    {
        var entries = new[] { Remote(null, 0, Poles), Remote(Cemar, 1, Poles, Lines) };
        var scope = Scope(
            new ProjectLayerOverride { TenantDomain = Cemar, LayerId = Poles.Id, Selectable = false },
            new ProjectLayerOverride { TenantDomain = Cemar, LayerId = Lines.Id, Visible = false });

        MapSelectionSources.Plan(entries, scope).Should().Equal(new MapSelectionSource(null, null));
    }
}
