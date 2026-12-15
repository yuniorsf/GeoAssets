using System.Net;
using System.Text.RegularExpressions;
using GeoAssets.Core.Localization;

namespace GeoAssets.IpBilling.UI.Components;

/// <summary>
/// What an IP-billing error banner shows for a failure (XD01-686): the server's messages name orders and municípios by
/// id (<c>ServiceOrder '{guid}' not found.</c>), so a not-found — a <see cref="KeyNotFoundException"/> or a 404 — becomes
/// the localized <c>ipBilling.errors.notFound</c>, and any other message is shown with every GUID shortened to the
/// <c>#xxxxxxxx</c> a <c>CopyableIdBadge</c> shows, never the full 36-character id.
/// </summary>
public static partial class IpBillingErrorText
{
    /// <summary>The not-found message's key.</summary>
    public const string NotFoundKey = "ipBilling.errors.notFound";

    private const int ShortLength = 8;

    /// <summary><paramref name="message"/> with every GUID replaced by <c>#</c> and its first eight characters; empty for null.</summary>
    public static string Sanitize(string? message) =>
        string.IsNullOrEmpty(message)
            ? string.Empty
            : GuidPattern().Replace(message, match => "#" + match.Groups["id"].Value[..ShortLength]);

    /// <summary>The banner text for <paramref name="ex"/>: the localized not-found message, else its sanitized message.</summary>
    public static string ForException(Exception ex, IJsonStringLocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(ex);
        ArgumentNullException.ThrowIfNull(localizer);

        return IsNotFound(ex) ? localizer[NotFoundKey] : Sanitize(ex.Message);
    }

    private static bool IsNotFound(Exception ex) =>
        ex is KeyNotFoundException
        || ex is HttpRequestException { StatusCode: HttpStatusCode.NotFound };

    [GeneratedRegex(@"\{?(?<id>[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\}?", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex GuidPattern();
}
