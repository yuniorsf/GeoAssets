using System.Security.Cryptography;
using System.Text;

namespace GeoAssets.FieldService.FieldWork;

/// <summary>
/// XD01-652: the key a field-work order's evidence photos are signed with (the <c>tenantSecret</c> of
/// <c>EvidenceHmacSigner</c>), derived from the host's one signing key, the order's organization and the order — so the
/// server re-derives it to verify an upload, the device is handed it per order to sign offline, and a key a device leaks
/// signs nothing but that one order's photos.
/// </summary>
public static class FieldWorkEvidenceKeys
{
    private const string Purpose = "geoassets.field-work-evidence.v1";

    /// <summary>The smallest signing key accepted, in bytes of its UTF-8 text.</summary>
    public const int MinimumSigningKeyLength = 32;

    public static string Derive(string signingKey, Guid organizationId, string serviceOrderId)
    {
        ArgumentException.ThrowIfNullOrEmpty(signingKey);
        ArgumentException.ThrowIfNullOrEmpty(serviceOrderId);

        var input = Encoding.UTF8.GetBytes($"{Purpose}|{organizationId:D}|{serviceOrderId}");
        return Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingKey), input));
    }
}
