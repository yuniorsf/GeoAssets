using System.Buffers;
using System.Text;
using System.Text.Json;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Interfaces;

namespace GeoAssets.Shared.Components.Map;

/// <summary>
/// The map tool bar's remembered choices (XD01-687), per device, user and tenant (<see cref="MapToolBarLogic.PreferencesKey"/>):
/// the last selection tool, the last Draw choice and the recently drawn types, newest first. Stored as JSON through
/// <see cref="IMapToolPreferenceStore"/>; anything unreadable reads as <see cref="Default"/>.
/// </summary>
public sealed record MapToolPreferences(MapSelectionTool LastSelectTool, MapDrawChoice? LastDrawChoice, IReadOnlyList<Guid> RecentTypeIds)
{
    /// <summary>Click, nothing drawn yet.</summary>
    public static MapToolPreferences Default { get; } = new(MapSelectionTool.ClickToggle, null, []);

    /// <summary>The JSON these preferences are stored as.</summary>
    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("lastSelectTool", LastSelectTool.ToString());
            if (LastDrawChoice is { } choice)
            {
                writer.WriteStartObject("lastDrawChoice");
                if (choice.AssetTypeId is { } typeId) writer.WriteString("assetTypeId", typeId);
                else writer.WriteNull("assetTypeId");
                writer.WriteString("geometry", choice.Geometry.ToString());
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteNull("lastDrawChoice");
            }

            writer.WriteStartArray("recentTypeIds");
            foreach (var id in RecentTypeIds ?? []) writer.WriteStringValue(id);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// The preferences <paramref name="json"/> holds: <see cref="Default"/> for null, blank or invalid JSON; a missing,
    /// <see cref="MapSelectionTool.None"/> or unknown tool reads as Click; a Draw choice that isn't a point, line or polygon
    /// as none; recent ids that aren't GUIDs are dropped (at most <see cref="MapDrawTypes.MaxRecent"/>). Never throws.
    /// </summary>
    public static MapToolPreferences FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Default;

            return new MapToolPreferences(ReadTool(root), ReadDrawChoice(root), ReadRecent(root));
        }
        catch (JsonException)
        {
            return Default;
        }
    }

    private static MapSelectionTool ReadTool(JsonElement root) =>
        root.TryGetProperty("lastSelectTool", out var value)
        && value.ValueKind == JsonValueKind.String
        && Enum.TryParse<MapSelectionTool>(value.GetString(), ignoreCase: true, out var tool)
        && Enum.IsDefined(tool)
        && tool != MapSelectionTool.None
            ? tool
            : MapSelectionTool.ClickToggle;

    private static MapDrawChoice? ReadDrawChoice(JsonElement root)
    {
        if (!root.TryGetProperty("lastDrawChoice", out var choice) || choice.ValueKind != JsonValueKind.Object) return null;
        if (!choice.TryGetProperty("geometry", out var geometryValue)
            || geometryValue.ValueKind != JsonValueKind.String
            || !Enum.TryParse<GeometryType>(geometryValue.GetString(), ignoreCase: true, out var geometry)
            || !Enum.IsDefined(geometry)
            || !MapDrawTypes.IsDrawable(geometry))
            return null;

        if (!choice.TryGetProperty("assetTypeId", out var typeValue) || typeValue.ValueKind == JsonValueKind.Null)
            return new MapDrawChoice(null, geometry);

        return typeValue.ValueKind == JsonValueKind.String && Guid.TryParse(typeValue.GetString(), out var typeId)
            ? new MapDrawChoice(typeId, geometry)
            : null;
    }

    private static IReadOnlyList<Guid> ReadRecent(JsonElement root)
    {
        if (!root.TryGetProperty("recentTypeIds", out var ids) || ids.ValueKind != JsonValueKind.Array) return [];

        return [.. ids.EnumerateArray()
            .Where(id => id.ValueKind == JsonValueKind.String)
            .Select(id => Guid.TryParse(id.GetString(), out var parsed) ? parsed : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Take(MapDrawTypes.MaxRecent)];
    }
}
