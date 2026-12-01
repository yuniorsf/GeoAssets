using System.Text.Json;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// The attribute names the style drawer offers (XD01-506) for classification, rotation and labels: the asset type's attribute
/// schema's top-level <c>properties</c> (<see cref="AssetType.AttributesSchemaJson"/>) and every attribute its rules read,
/// ordinal-sorted and distinct. The pickers also take free text — a feature may carry attributes no schema names.
/// </summary>
public static class AssetTypeAttributeKeys
{
    /// <summary>The known attribute names of <paramref name="assetType"/>.</summary>
    public static IReadOnlyList<string> Of(AssetType assetType, IEnumerable<LayerRule> rules)
    {
        ArgumentNullException.ThrowIfNull(assetType);
        ArgumentNullException.ThrowIfNull(rules);
        return [.. SchemaKeys(assetType.AttributesSchemaJson)
            .Concat(rules.SelectMany(r => r.Conditions).Select(c => c.Attribute))
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>The top-level property names of the JSON Schema <paramref name="schemaJson"/>; none when it is blank or not one.</summary>
    public static IReadOnlyList<string> SchemaKeys(string? schemaJson)
    {
        if (string.IsNullOrWhiteSpace(schemaJson)) return [];
        try
        {
            using var doc = JsonDocument.Parse(schemaJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("properties", out var properties)
                   && properties.ValueKind == JsonValueKind.Object
                ? [.. properties.EnumerateObject().Select(p => p.Name)]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
