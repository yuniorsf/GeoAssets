using FluentAssertions;
using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;
using GeoAssets.Projects.Persistence;
using GeoAssets.Projects.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GeoAssets.Projects.EFCore.Tests;

/// <summary>
/// Project schema v3 (XD01-511) through <see cref="EFProjectRepository"/>: a row written at v2 opens as v3 with an empty
/// marker shape library and every v2 value unchanged (the row untouched until the next write), and a v3 library — shapes,
/// anchors, and the overrides naming them on two tenants — saves and reopens identical.
/// </summary>
public class EFProjectRepositorySchemaV3Tests
{
    private static readonly Guid Poste = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Rule = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid Recloser = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    private static readonly Guid Pin = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    private static readonly string V2LayerScopeJson =
        $$$"""{"overrides":[{"tenantDomain":"cemar.local","layerId":"{{{Poste}}}","visible":true,"sortOrder":2,"selectable":false,"style":{"color":"#ff0000","markerShape":"triangle"}}],"ruleOverrides":[{"tenantDomain":null,"assetTypeId":"{{{Poste}}}","ruleId":"{{{Rule}}}","visible":true,"selectable":true,"styleOverride":{"markerShape":"star"}}],"classifications":[],"labels":[]}""";

    private static ProjectRow V2Row(ProjectKind kind = ProjectKind.General, Guid? parentId = null, string? layerScopeJson = null) => new()
    {
        Id                 = Guid.NewGuid(),
        Name               = "Schema v2",
        OrganizationId     = Guid.NewGuid(),
        CreatedByUserId    = Guid.NewGuid(),
        CreatedAt          = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc),
        UpdatedAt          = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc),
        SchemaVersion      = 2,
        Kind               = kind,
        ParentProjectId    = parentId,
        LayerScopeJson     = layerScopeJson,
    };

    private static async Task SeedAsync(SqliteFixture fixture, ProjectRow row)
    {
        await using var ctx = fixture.NewContext();
        ctx.Projects.Add(row);
        await ctx.SaveChangesAsync();
    }

    private static async Task<ProjectRow> RawRowAsync(SqliteFixture fixture, Guid id)
    {
        await using var ctx = fixture.NewContext();
        return await ctx.Projects.AsNoTracking().FirstAsync(p => p.Id == id);
    }

    private static ProjectLayerScope LibraryScope() => new()
    {
        Overrides =
        [
            new ProjectLayerOverride
            {
                LayerId = Poste, Visible = true, SortOrder = 1,
                Style = new ProjectStyleOverride { MarkerShape = MarkerShape.Custom, MarkerSymbolId = Recloser, Color = "#df8e1d", RotationAngle = 30, OffsetX = 2 },
            },
            new ProjectLayerOverride
            {
                TenantDomain = "cemar.local", LayerId = Poste, Visible = true, SortOrder = 1,
                Style = new ProjectStyleOverride { MarkerShape = MarkerShape.Custom, MarkerSymbolId = Recloser },
            },
        ],
        RuleOverrides =
        [
            new ProjectRuleOverride
            {
                AssetTypeId = Poste, RuleId = Rule,
                StyleOverride = new ProjectStyleOverride { MarkerShape = MarkerShape.Custom, MarkerSymbolId = Pin, Color = "#40a02b" },
            },
        ],
        MarkerSymbols =
        [
            ProjectMarkerSymbols.Create(Recloser, "Recloser",
                SvgPathOutline.Parse("M -1 -1 L 1 -1 L 1 1 L -1 1 Z M 0.55 0 A 0.55 0.55 0 1 0 -0.55 0 A 0.55 0.55 0 1 0 0.55 0 Z")),
            ProjectMarkerSymbols.Create(Pin, "Pin",
                SvgPathOutline.Parse("M 0 1 C -0.35 0.45 -0.75 0.05 -0.75 -0.3 A 0.75 0.75 0 1 1 0.75 -0.3 C 0.75 0.05 0.35 0.45 0 1 Z"), MarkerSymbolAnchor.Bottom),
        ],
    };

    // ── v2 rows open as v3 ───────────────────────────────────────────────────

    [Fact]
    public async Task GetByIdAsync_V2Row_ReadsAsV3WithAnEmptyLibraryAndItsValuesUnchanged()
    {
        using var fixture = new SqliteFixture();
        var row = V2Row(layerScopeJson: V2LayerScopeJson);
        await SeedAsync(fixture, row);

        var loaded = (await new EFProjectRepository(fixture.NewContext(), TimeProvider.System).GetByIdAsync(row.Id))!;

        loaded.SchemaVersion.Should().Be(3);
        var scope = loaded.LayerScope!;
        scope.MarkerSymbols.Should().BeEmpty();
        scope.Overrides.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            TenantDomain = "cemar.local", LayerId = Poste, Visible = true, SortOrder = 2, Selectable = false,
            Style = new { Color = "#ff0000", MarkerShape = MarkerShape.Triangle, MarkerSymbolId = (Guid?)null },
        });
        scope.RuleOverrides.Should().ContainSingle().Which.StyleOverride!.MarkerShape.Should().Be(MarkerShape.Star);
    }

    [Fact]
    public async Task GetByIdAsync_V2Row_LeavesTheStoredRowUntouched()
    {
        using var fixture = new SqliteFixture();
        var row = V2Row(layerScopeJson: V2LayerScopeJson);
        await SeedAsync(fixture, row);
        await using var ctx = fixture.NewContext();

        await new EFProjectRepository(ctx, TimeProvider.System).GetByIdAsync(row.Id);
        await ctx.SaveChangesAsync();

        var stored = await RawRowAsync(fixture, row.Id);
        stored.SchemaVersion.Should().Be(2);
        stored.LayerScopeJson.Should().Be(V2LayerScopeJson);
    }

    [Fact]
    public async Task GetByIdAsync_V2UserForkWithANullScope_StaysNull_ItInheritsItsGeneralsLibrary()
    {
        using var fixture = new SqliteFixture();
        var parent = V2Row(layerScopeJson: V2LayerScopeJson);
        var fork = V2Row(ProjectKind.User, parent.Id);
        await SeedAsync(fixture, parent);
        await SeedAsync(fixture, fork);

        var loaded = (await new EFProjectRepository(fixture.NewContext(), TimeProvider.System).GetByIdAsync(fork.Id))!;

        loaded.SchemaVersion.Should().Be(3);
        loaded.LayerScope.Should().BeNull();
    }

    [Fact]
    public async Task UpdateAsync_AfterReadingAV2Row_PersistsV3AndAnEmptyLibrary()
    {
        using var fixture = new SqliteFixture();
        var row = V2Row(layerScopeJson: V2LayerScopeJson);
        await SeedAsync(fixture, row);
        var repo = new EFProjectRepository(fixture.NewContext(), TimeProvider.System);
        var loaded = (await repo.GetByIdAsync(row.Id))!;

        await repo.UpdateAsync(loaded);

        var stored = await RawRowAsync(fixture, row.Id);
        stored.SchemaVersion.Should().Be(3);
        stored.LayerScopeJson.Should().Contain("\"markerSymbols\":[]");
        var reloaded = (await new EFProjectRepository(fixture.NewContext(), TimeProvider.System).GetByIdAsync(row.Id))!;
        reloaded.LayerScope.Should().BeEquivalentTo(loaded.LayerScope, o => o.WithStrictOrdering());
    }

    // ── v3 libraries round-trip ──────────────────────────────────────────────

    [Fact]
    public async Task AddAsync_ThenGetById_RoundTripsTheLibraryAndItsUses()
    {
        using var fixture = new SqliteFixture();
        var project = new Project { Name = "v3", Kind = ProjectKind.General, LayerScope = LibraryScope() };

        await new EFProjectRepository(fixture.NewContext(), TimeProvider.System).AddAsync(project);
        var loaded = (await new EFProjectRepository(fixture.NewContext(), TimeProvider.System).GetByIdAsync(project.Id))!;

        loaded.SchemaVersion.Should().Be(3);
        loaded.LayerScope.Should().BeEquivalentTo(project.LayerScope, o => o.WithStrictOrdering());
        var json = (await RawRowAsync(fixture, project.Id)).LayerScopeJson;
        json.Should().Contain("\"markerShape\":\"custom\"").And.Contain("\"anchor\":\"bottom\"")
            .And.Contain($"\"markerSymbolId\":\"{Recloser}\"").And.Contain("\"version\":\"");
    }

    [Fact]
    public async Task UpdateAsync_AnEditedLibrary_ReopensIdentical()
    {
        using var fixture = new SqliteFixture();
        var repo = new EFProjectRepository(fixture.NewContext(), TimeProvider.System);
        var project = new Project { Name = "v3", Kind = ProjectKind.General, LayerScope = LibraryScope() };
        await repo.AddAsync(project);

        project.LayerScope!.MarkerSymbols[0] = ProjectMarkerSymbols.Create(Recloser, "Recloser v2", SvgPathOutline.Parse("M 0 0 L 10 0 L 5 10 Z"));
        project.LayerScope.MarkerSymbols.RemoveAt(1);
        await repo.UpdateAsync(project);
        var loaded = (await new EFProjectRepository(fixture.NewContext(), TimeProvider.System).GetByIdAsync(project.Id))!;

        loaded.LayerScope.Should().BeEquivalentTo(project.LayerScope, o => o.WithStrictOrdering());
        loaded.LayerScope!.MarkerSymbols.Should().ContainSingle().Which.Version.Should().Be(SvgPathOutline.VersionOf("M -1 -1 L 1 -1 L 0 1 Z"));
    }

    [Fact]
    public async Task GetByIdAsync_AV3RowWithANullLibrary_ReadsAnEmptyOne()
    {
        using var fixture = new SqliteFixture();
        var row = V2Row(layerScopeJson: """{"overrides":[],"markerSymbols":null}""");
        row.SchemaVersion = 3;
        await SeedAsync(fixture, row);

        var loaded = (await new EFProjectRepository(fixture.NewContext(), TimeProvider.System).GetByIdAsync(row.Id))!;

        loaded.LayerScope!.MarkerSymbols.Should().NotBeNull().And.BeEmpty();
    }
}
