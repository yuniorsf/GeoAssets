using System.Text.Json;
using System.Text.Json.Nodes;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Projects.Persistence.Entities;

namespace GeoAssets.Projects.Persistence;

/// <summary>
/// Converts between the domain <see cref="Project"/> and the EF entity <see cref="ProjectRow"/>.
///
/// The four scope properties are serialised to nullable JSON text columns, preserving <c>null</c>
/// exactly (never collapsing it to an empty JSON array/object) — see <see cref="ProjectRow"/>'s
/// doc comment for why that distinction matters.
///
/// A row persisted at an older <see cref="Project.SchemaVersion"/> is upgraded on read through
/// <see cref="ProjectSchemaMigrator"/> (XD01-501) and returned at <see cref="Project.CurrentSchemaVersion"/>;
/// the row itself is left untouched until the Project is next written.
/// </summary>
internal static class ProjectMapper
{
    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNamingPolicy   = JsonNamingPolicy.CamelCase,
        WriteIndented          = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    // ── Domain → EF ───────────────────────────────────────────────────────────

    public static ProjectRow ToRow(Project project) => new()
    {
        Id              = project.Id,
        Name            = project.Name,
        Description     = project.Description,
        OrganizationId  = project.OrganizationId,
        CreatedByUserId = project.CreatedByUserId,
        CreatedAt       = project.CreatedAt,
        UpdatedAt       = project.UpdatedAt,
        SchemaVersion   = project.SchemaVersion,
        Kind            = project.Kind,
        ParentProjectId = project.ParentProjectId,
        ProvidersJson      = Serialize(project.Providers),
        AssetTypeScopeJson = Serialize(project.AssetTypeScope),
        LayerScopeJson     = Serialize(project.LayerScope),
        ViewStateJson      = Serialize(project.ViewState),
    };

    // ── EF → Domain ───────────────────────────────────────────────────────────

    public static Project ToDomain(ProjectRow row)
    {
        var scopes = CurrentScopes(row);
        return new()
        {
            Id              = row.Id,
            Name            = row.Name,
            Description     = row.Description,
            OrganizationId  = row.OrganizationId,
            CreatedByUserId = row.CreatedByUserId,
            CreatedAt       = row.CreatedAt,
            UpdatedAt       = row.UpdatedAt,
            SchemaVersion   = scopes.SchemaVersion,
            Kind            = row.Kind,
            ParentProjectId = row.ParentProjectId,
            Providers      = Deserialize<List<ProjectProviderEntry>>(scopes.ProvidersJson),
            AssetTypeScope = Deserialize<ProjectAssetTypeScope>(scopes.AssetTypeScopeJson),
            LayerScope     = Deserialize<ProjectLayerScope>(scopes.LayerScopeJson),
            ViewState      = Deserialize<ProjectViewState>(scopes.ViewStateJson),
        };
    }

    // ── Schema upgrade on read (XD01-501) ─────────────────────────────────────

    private static ScopesJson CurrentScopes(ProjectRow row)
    {
        var stored = new ScopesJson(row.SchemaVersion, row.ProvidersJson, row.AssetTypeScopeJson, row.LayerScopeJson, row.ViewStateJson);
        if (row.SchemaVersion >= Project.CurrentSchemaVersion)
            return stored;

        var payload = new JsonObject
        {
            ["schemaVersion"]  = row.SchemaVersion,
            ["providers"]      = Parse(stored.ProvidersJson),
            ["assetTypeScope"] = Parse(stored.AssetTypeScopeJson),
            ["layerScope"]     = Parse(stored.LayerScopeJson),
            ["viewState"]      = Parse(stored.ViewStateJson),
        };
        var migrated = ProjectSchemaMigrator.Migrate(payload, row.SchemaVersion, Project.CurrentSchemaVersion).AsObject();

        return new ScopesJson(
            Project.CurrentSchemaVersion,
            migrated["providers"]?.ToJsonString(),
            migrated["assetTypeScope"]?.ToJsonString(),
            migrated["layerScope"]?.ToJsonString(),
            migrated["viewState"]?.ToJsonString());
    }

    private static JsonNode? Parse(string? json) => json is null ? null : JsonNode.Parse(json);

    private readonly record struct ScopesJson(
        int SchemaVersion, string? ProvidersJson, string? AssetTypeScopeJson, string? LayerScopeJson, string? ViewStateJson);

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string? Serialize<T>(T? value) where T : class =>
        value is null ? null : JsonSerializer.Serialize(value, _json);

    private static T? Deserialize<T>(string? json) where T : class =>
        json is null ? null : JsonSerializer.Deserialize<T>(json, _json);
}
