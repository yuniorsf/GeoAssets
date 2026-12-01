using System.Globalization;
using System.Text;
using System.Text.Json;

namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// The <c>NOTIFY</c> channel and payload of a <see cref="FeatureWriteAnnouncement"/> (XD01-508). JSON:
/// <list type="bullet">
///   <item>features: <c>{"o":origin,"s":scope(N),"i":[featureId, …]}</c></item>
///   <item>whole scope: <c>{"o":origin,"s":scope(N)}</c></item>
///   <item>unknown: <c>{"o":origin,"x":1}</c></item>
/// </list>
/// The scope is the organization id in <c>N</c> format (32 hex digits; all zeros = the shared features). A features
/// announcement whose payload would exceed <see cref="MaxPayloadBytes"/> UTF-8 bytes is sent as its whole scope instead
/// (PostgreSQL refuses a payload of 8,000 bytes or more; at most 36 characters per id, that is about 175 ids). A payload
/// that can't be read decodes as <see cref="FeatureWriteExtent.Unknown"/>.
/// </summary>
public static class FeatureWriteNotifications
{
    /// <summary>The <c>LISTEN</c>/<c>NOTIFY</c> channel.</summary>
    public const string Channel = "geoassets_feature_writes";

    /// <summary>The largest payload sent with its ids; a larger one is sent as its whole scope.</summary>
    public const int MaxPayloadBytes = 7_000;

    /// <summary>The payload of <paramref name="announcement"/>, at most <see cref="MaxPayloadBytes"/> UTF-8 bytes.</summary>
    public static string Encode(FeatureWriteAnnouncement announcement) => Encode(announcement, out _);

    /// <summary><see cref="Encode(FeatureWriteAnnouncement)"/>, answering the extent actually sent.</summary>
    internal static string Encode(FeatureWriteAnnouncement announcement, out FeatureWriteExtent sent)
    {
        ArgumentNullException.ThrowIfNull(announcement);

        sent = announcement.Extent;
        if (announcement.Extent == FeatureWriteExtent.Unknown)
            return Write(announcement.Origin, scope: null, ids: null);

        if (announcement.Extent == FeatureWriteExtent.Features)
        {
            var withIds = Write(announcement.Origin, announcement.OrganizationId, announcement.FeatureIds);
            if (Encoding.UTF8.GetByteCount(withIds) <= MaxPayloadBytes) return withIds;
        }

        sent = FeatureWriteExtent.Scope;
        return Write(announcement.Origin, announcement.OrganizationId, ids: null);
    }

    /// <summary>The announcement <paramref name="payload"/> carries; <see cref="FeatureWriteExtent.Unknown"/> when it can't be read.</summary>
    public static FeatureWriteAnnouncement Decode(string payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var origin = root.GetProperty("o").GetString() ?? string.Empty;
            if (root.TryGetProperty("x", out _)) return FeatureWriteAnnouncement.Unknown(origin);

            var scope = Guid.ParseExact(root.GetProperty("s").GetString() ?? string.Empty, "N");
            if (!root.TryGetProperty("i", out var ids)) return FeatureWriteAnnouncement.ForScope(origin, scope);

            var featureIds = new List<string>(ids.GetArrayLength());
            foreach (var id in ids.EnumerateArray())
                featureIds.Add(id.GetString() ?? throw new FormatException("A feature id is null."));

            return FeatureWriteAnnouncement.ForFeatures(origin, scope, featureIds);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException
                                       or ArgumentException)
        {
            return FeatureWriteAnnouncement.Unknown(string.Empty);
        }
    }

    private static string Write(string origin, Guid? scope, IReadOnlyList<string>? ids)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("o", origin);
            if (scope is { } organizationId)
            {
                json.WriteString("s", organizationId.ToString("N", CultureInfo.InvariantCulture));
                if (ids is not null)
                {
                    json.WriteStartArray("i");
                    foreach (var id in ids)
                        json.WriteStringValue(id);
                    json.WriteEndArray();
                }
            }
            else
            {
                json.WriteNumber("x", 1);
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
