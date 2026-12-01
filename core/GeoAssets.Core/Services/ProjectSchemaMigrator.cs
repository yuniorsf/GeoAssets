using System.Text.Json.Nodes;
using GeoAssets.Core.Models;

namespace GeoAssets.Core.Services;

/// <summary>
/// Upgrades a persisted <see cref="Project"/> JSON payload from an older <see cref="Project.SchemaVersion"/>
/// to the current one. Applied at the deserialize boundary, orthogonal to any EF Core schema migrations —
/// this only concerns the shape of the JSON payload itself.
/// </summary>
public static class ProjectSchemaMigrator
{
    /// <summary>One upgrade step per entry, keyed by the version being upgraded <i>from</i>. Add an entry here (and bump
    /// <see cref="Project.CurrentSchemaVersion"/>) the next time the persisted shape changes.</summary>
    private static readonly Dictionary<int, Func<JsonNode, JsonNode>> Migrations = new()
    {
        [1] = UpgradeV1ToV2,
        [2] = UpgradeV2ToV3,
    };

    /// <summary>Upgrades <paramref name="payload"/> from <paramref name="fromVersion"/> to <paramref name="toVersion"/>,
    /// one registered step at a time. A no-op when the two versions are equal.</summary>
    /// <exception cref="InvalidOperationException">No migration is registered for an intermediate version.</exception>
    public static JsonNode Migrate(JsonNode payload, int fromVersion, int toVersion)
    {
        var current = payload;

        for (var version = fromVersion; version < toVersion; version++)
        {
            if (!Migrations.TryGetValue(version, out var migrate))
                throw new InvalidOperationException(
                    $"No Project schema migration registered to upgrade from version {version}.");

            current = migrate(current);
        }

        return current;
    }

    /// <summary>
    /// v1 → v2 (XD01-501), lossless: a non-null <c>layerScope</c> gains the empty <c>ruleOverrides</c>,
    /// <c>classifications</c> and <c>labels</c> lists and each of its <c>overrides</c> a <c>tenantDomain</c> of
    /// <c>null</c> (the shared kernel) and <c>selectable: true</c>; every value already present is kept, and a
    /// <c>null</c>/absent <c>layerScope</c> (a User Project still inheriting it) stays as it is. The payload's
    /// <c>schemaVersion</c> becomes 2. Property names are the camelCase ones every Project serializer writes.
    /// </summary>
    private static JsonNode UpgradeV1ToV2(JsonNode payload)
    {
        if (payload is not JsonObject project)
            return payload;

        if (project["layerScope"] is JsonObject scope)
        {
            if (scope["overrides"] is JsonArray overrides)
            {
                foreach (var entry in overrides.OfType<JsonObject>())
                {
                    AddIfMissing(entry, "tenantDomain", () => null);
                    AddIfMissing(entry, "selectable", () => JsonValue.Create(true));
                }
            }

            AddIfMissing(scope, "ruleOverrides", () => new JsonArray());
            AddIfMissing(scope, "classifications", () => new JsonArray());
            AddIfMissing(scope, "labels", () => new JsonArray());
        }

        project["schemaVersion"] = 2;
        return project;
    }

    /// <summary>
    /// v2 → v3 (XD01-511), lossless: a non-null <c>layerScope</c> gains an empty <c>markerSymbols</c> list (the Project's
    /// marker shape library); every value already present is kept, and a <c>null</c>/absent <c>layerScope</c> stays as it is.
    /// The payload's <c>schemaVersion</c> becomes 3.
    /// </summary>
    private static JsonNode UpgradeV2ToV3(JsonNode payload)
    {
        if (payload is not JsonObject project)
            return payload;

        if (project["layerScope"] is JsonObject scope)
            AddIfMissing(scope, "markerSymbols", () => new JsonArray());

        project["schemaVersion"] = 3;
        return project;
    }

    private static void AddIfMissing(JsonObject target, string propertyName, Func<JsonNode?> value)
    {
        if (!target.ContainsKey(propertyName))
            target[propertyName] = value();
    }
}
