using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Projects.Persistence;
using GeoAssets.Projects.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GeoAssets.Projects.EFCore.Tests;

/// <summary>
/// Project schema v2 (XD01-501) through <see cref="EFProjectRepository"/>: a row persisted at v1 is upgraded on read
/// (and left untouched until the next write), and a v2 row round-trips every new LayerScope field.
/// </summary>
public class EFProjectRepositorySchemaV2Tests
{
    private static readonly Guid LayerA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid LayerB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly string V1LayerScopeJson =
        $$$"""{"overrides":[{"layerId":"{{{LayerA}}}","visible":true,"sortOrder":0},{"layerId":"{{{LayerB}}}","visible":false,"sortOrder":1}]}""";

    private const string V1ProvidersJson =
        """[{"entryId":"33333333-3333-3333-3333-333333333333","position":0,"name":"Field GPS","pluginId":"geoassets.plugin.gps","values":{"endpoint":"https://example.com"},"isOpen":true,"isEnabled":true,"isActive":true}]""";

    private const string V1AssetTypeScopeJson = """{"visibleAssetTypeIds":["44444444-4444-4444-4444-444444444444"]}""";

    private const string V1ViewStateJson = """{"lat":18.5,"lon":-69.9,"zoom":10}""";

    private static ProjectRow V1Row(ProjectKind kind = ProjectKind.General, Guid? parentId = null, string? layerScopeJson = null) => new()
    {
        Id                 = Guid.NewGuid(),
        Name               = "Legacy",
        Description        = "Written at schema v1",
        OrganizationId     = Guid.NewGuid(),
        CreatedByUserId    = Guid.NewGuid(),
        CreatedAt          = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc),
        UpdatedAt          = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc),
        SchemaVersion      = 1,
        Kind               = kind,
        ParentProjectId    = parentId,
        ProvidersJson      = kind == ProjectKind.General ? V1ProvidersJson : null,
        AssetTypeScopeJson = kind == ProjectKind.General ? V1AssetTypeScopeJson : null,
        LayerScopeJson     = layerScopeJson,
        ViewStateJson      = kind == ProjectKind.General ? V1ViewStateJson : null,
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

    private static ProjectLayerScope FullV2LayerScope() => new()
    {
        Overrides =
        [
            new ProjectLayerOverride
            {
                TenantDomain = "coelba.local", LayerId = LayerA, Visible = true, SortOrder = 2, Selectable = false,
                Style = new ProjectStyleOverride { Color = "#89b4fa", FillOpacity = 0.4, DashArray = "5, 5", LineOffset = 2, RotationField = "azimuth" },
            },
        ],
        RuleOverrides =
        [
            new ProjectRuleOverride
            {
                TenantDomain = "coelba.local", AssetTypeId = Guid.NewGuid(), RuleId = Guid.NewGuid(), Visible = false,
                Selectable = false, PriorityOverride = 7, StyleOverride = new ProjectStyleOverride { Weight = 3, Radius = 5 },
            },
        ],
        Classifications =
        [
            new ProjectClassificationScheme
            {
                TenantDomain = "coelba.local", AssetTypeId = Guid.NewGuid(), FieldName = "height",
                Method = ProjectClassificationMethod.EqualInterval, PaletteId = "viridis", MinSize = 4, MaxSize = 16,
                Classes =
                [
                    new ProjectClassificationClass { Min = 0, Max = 10, Label = "0 – 10", Color = "#40a02b", Count = 42 },
                    new ProjectClassificationClass { Min = 10, Max = 20, Label = "10 – 20", Color = "#df8e1d", Visible = false, Selectable = false },
                ],
            },
        ],
        Labels =
        [
            new ProjectLabelConfig
            {
                AssetTypeId = Guid.NewGuid(), Enabled = true, TextField = "code", FontSize = 13, TextColor = "#cdd6f4",
                HaloColor = "#1e1e2e", HaloWidth = 2, OffsetX = 1, OffsetY = -1, RotationAngle = 30, MinZoom = 15,
            },
        ],
    };

    // ── v1 rows are upgraded on read ─────────────────────────────────────────

    [Fact]
    public async Task GetByIdAsync_V1Row_ReadsAsV2WithDefaultedOverrideFieldsAndEmptyLists()
    {
        using var fixture = new SqliteFixture();
        var row = V1Row(layerScopeJson: V1LayerScopeJson);
        await SeedAsync(fixture, row);
        var repo = new EFProjectRepository(fixture.NewContext(), TimeProvider.System);

        var loaded = await repo.GetByIdAsync(row.Id);

        loaded!.SchemaVersion.Should().Be(Project.CurrentSchemaVersion);
        var scope = loaded.LayerScope!;
        scope.Overrides.Select(o => (o.LayerId, o.Visible, o.SortOrder)).Should().Equal((LayerA, true, 0), (LayerB, false, 1));
        scope.Overrides.Should().OnlyContain(o => o.TenantDomain == null && o.Selectable && o.Style == null);
        scope.RuleOverrides.Should().BeEmpty();
        scope.Classifications.Should().BeEmpty();
        scope.Labels.Should().BeEmpty();
    }

    [Fact]
    public async Task GetByIdAsync_V1Row_KeepsItsOtherScopesUnchanged()
    {
        using var fixture = new SqliteFixture();
        var row = V1Row(layerScopeJson: V1LayerScopeJson);
        await SeedAsync(fixture, row);
        var repo = new EFProjectRepository(fixture.NewContext(), TimeProvider.System);

        var loaded = (await repo.GetByIdAsync(row.Id))!;

        loaded.Name.Should().Be("Legacy");
        loaded.Providers.Should().ContainSingle().Which.Values.Should().ContainKey("endpoint").WhoseValue.Should().Be("https://example.com");
        loaded.Providers![0].EntryId.Should().Be(Guid.Parse("33333333-3333-3333-3333-333333333333"));
        loaded.AssetTypeScope!.VisibleAssetTypeIds.Should().Equal(Guid.Parse("44444444-4444-4444-4444-444444444444"));
        loaded.ViewState.Should().BeEquivalentTo(new ProjectViewState { Lat = 18.5, Lon = -69.9, Zoom = 10 });
    }

    [Fact]
    public async Task GetByIdAsync_V1UserRowWithNullLayerScope_StaysNullAndReadsAsV2()
    {
        using var fixture = new SqliteFixture();
        var parent = V1Row(layerScopeJson: V1LayerScopeJson);
        var fork = V1Row(ProjectKind.User, parent.Id);
        await SeedAsync(fixture, parent);
        await SeedAsync(fixture, fork);
        var repo = new EFProjectRepository(fixture.NewContext(), TimeProvider.System);

        var loaded = (await repo.GetByIdAsync(fork.Id))!;

        loaded.SchemaVersion.Should().Be(Project.CurrentSchemaVersion);
        loaded.LayerScope.Should().BeNull();
        loaded.Providers.Should().BeNull();
        loaded.AssetTypeScope.Should().BeNull();
        loaded.ViewState.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdAsync_V1Row_LeavesTheStoredRowUntouched()
    {
        using var fixture = new SqliteFixture();
        var row = V1Row(layerScopeJson: V1LayerScopeJson);
        await SeedAsync(fixture, row);
        await using var ctx = fixture.NewContext();
        var repo = new EFProjectRepository(ctx, TimeProvider.System);

        await repo.GetByIdAsync(row.Id);
        await ctx.SaveChangesAsync();

        var stored = await RawRowAsync(fixture, row.Id);
        stored.SchemaVersion.Should().Be(1);
        stored.LayerScopeJson.Should().Be(V1LayerScopeJson);
        stored.ProvidersJson.Should().Be(V1ProvidersJson);
        stored.ViewStateJson.Should().Be(V1ViewStateJson);
    }

    [Fact]
    public async Task GetByOrganizationAsync_V1Row_IsUpgradedLikeGetById()
    {
        using var fixture = new SqliteFixture();
        var row = V1Row(layerScopeJson: V1LayerScopeJson);
        await SeedAsync(fixture, row);
        var repo = new EFProjectRepository(fixture.NewContext(), TimeProvider.System);

        var loaded = (await repo.GetByOrganizationAsync(row.OrganizationId)).Should().ContainSingle().Subject;

        loaded.SchemaVersion.Should().Be(Project.CurrentSchemaVersion);
        loaded.LayerScope!.Overrides.Should().OnlyContain(o => o.Selectable && o.TenantDomain == null);
        loaded.LayerScope.RuleOverrides.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateAsync_AfterReadingAV1Row_PersistsSchemaVersion2AndTheV2Shape()
    {
        using var fixture = new SqliteFixture();
        var row = V1Row(layerScopeJson: V1LayerScopeJson);
        await SeedAsync(fixture, row);
        var repo = new EFProjectRepository(fixture.NewContext(), TimeProvider.System);
        var loaded = (await repo.GetByIdAsync(row.Id))!;

        await repo.UpdateAsync(loaded);

        var stored = await RawRowAsync(fixture, row.Id);
        stored.SchemaVersion.Should().Be(Project.CurrentSchemaVersion);
        stored.LayerScopeJson.Should().Contain("\"selectable\":true")
            .And.Contain("\"ruleOverrides\":[]").And.Contain("\"classifications\":[]").And.Contain("\"labels\":[]");
        var reloaded = (await new EFProjectRepository(fixture.NewContext(), TimeProvider.System).GetByIdAsync(row.Id))!;
        reloaded.LayerScope.Should().BeEquivalentTo(loaded.LayerScope, o => o.WithStrictOrdering());
    }

    // ── v2 rows round-trip ───────────────────────────────────────────────────

    [Fact]
    public async Task AddAsync_ThenGetById_RoundTripsEveryV2LayerScopeField()
    {
        using var fixture = new SqliteFixture();
        var repo = new EFProjectRepository(fixture.NewContext(), TimeProvider.System);
        var project = new Project { Name = "v2", Kind = ProjectKind.General, LayerScope = FullV2LayerScope() };

        await repo.AddAsync(project);
        var loaded = await new EFProjectRepository(fixture.NewContext(), TimeProvider.System).GetByIdAsync(project.Id);

        loaded!.SchemaVersion.Should().Be(Project.CurrentSchemaVersion);
        loaded.LayerScope.Should().BeEquivalentTo(project.LayerScope, o => o.WithStrictOrdering());
        (await RawRowAsync(fixture, project.Id)).LayerScopeJson.Should().Contain("\"method\":\"equalInterval\"");
    }

    [Fact]
    public async Task UpdateAsync_V2LayerScope_RoundTripsEveryField()
    {
        using var fixture = new SqliteFixture();
        var repo = new EFProjectRepository(fixture.NewContext(), TimeProvider.System);
        var project = new Project { Name = "v2", Kind = ProjectKind.General, LayerScope = new ProjectLayerScope() };
        await repo.AddAsync(project);

        project.LayerScope = FullV2LayerScope();
        await repo.UpdateAsync(project);
        var loaded = await new EFProjectRepository(fixture.NewContext(), TimeProvider.System).GetByIdAsync(project.Id);

        loaded!.LayerScope.Should().BeEquivalentTo(project.LayerScope, o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task GetByIdAsync_V2RowStoredWithNullLists_ReadsThemAsEmpty()
    {
        using var fixture = new SqliteFixture();
        var row = V1Row(layerScopeJson: """{"overrides":[],"ruleOverrides":null,"classifications":null,"labels":null}""");
        row.SchemaVersion = 2;
        await SeedAsync(fixture, row);
        var repo = new EFProjectRepository(fixture.NewContext(), TimeProvider.System);

        var scope = (await repo.GetByIdAsync(row.Id))!.LayerScope!;

        scope.RuleOverrides.Should().NotBeNull().And.BeEmpty();
        scope.Classifications.Should().NotBeNull().And.BeEmpty();
        scope.Labels.Should().NotBeNull().And.BeEmpty();
    }
}
