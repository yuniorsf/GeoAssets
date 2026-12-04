using System.Globalization;
using System.Net.Http.Headers;

namespace GeoAssets.Provider.PMTiles.Remote;

/// <summary>
/// The checks a <c>206 Partial Content</c> answer to one range request must pass (XD01-549), pure so they are tested
/// without a server: its <c>Content-Range</c> (<see cref="Validate"/>) and the length of its body
/// (<see cref="CheckBodyLength"/>).
/// </summary>
internal static class PMTilesRangeResponse
{
    /// <summary>
    /// The range <paramref name="contentRange"/> announces for a request of <paramref name="length"/> bytes at
    /// <paramref name="offset"/>: a <c>bytes</c> range with the archive's complete length, starting at
    /// <paramref name="offset"/> and ending where the request does — or, for the <paramref name="head"/> read only, at the
    /// archive's last byte when the archive is shorter than the request.
    /// </summary>
    /// <exception cref="PMTilesRemoteException"><see cref="PMTilesRemoteFailure.InvalidContentRange"/>: the header is missing, unreadable or not that range.</exception>
    /// <exception cref="PMTilesFormatException">A read past the head asked for bytes beyond the archive's end.</exception>
    public static PMTilesServedRange Validate(ulong offset, int length, bool head, string? contentRange, string archive)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        if (string.IsNullOrWhiteSpace(contentRange))
            throw Invalid(archive, "the 206 answer has no Content-Range");
        if (!ContentRangeHeaderValue.TryParse(contentRange, out var range)
            || !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
            || range.From is not { } from
            || range.To is not { } to)
        {
            throw Invalid(archive, $"Content-Range '{contentRange}' is not a byte range");
        }

        if (range.Length is not { } complete)
            throw Invalid(archive, $"Content-Range '{contentRange}' doesn't give the archive's length");

        var requestedLast = checked(offset + (ulong)length - 1);
        if ((ulong)from != offset || (ulong)to > requestedLast)
            throw Invalid(archive, $"Content-Range '{contentRange}' is not the requested bytes {Range(offset, requestedLast)}");

        if ((ulong)to < requestedLast)
        {
            if (to != complete - 1)
                throw Invalid(archive, $"Content-Range '{contentRange}' is shorter than the requested bytes {Range(offset, requestedLast)}");
            if (!head)
                throw new PMTilesFormatException($"The PMTiles archive ends before byte {(requestedLast + 1).ToString(CultureInfo.InvariantCulture)}.");
        }

        return new PMTilesServedRange(checked((int)(to - from + 1)), complete);
    }

    /// <summary>Checks a body's declared <paramref name="contentLength"/> against the <paramref name="expected"/> bytes of its range.</summary>
    /// <exception cref="PMTilesRemoteException"><see cref="PMTilesRemoteFailure.Truncated"/> when shorter, <see cref="PMTilesRemoteFailure.InvalidContentRange"/> when longer.</exception>
    public static void CheckBodyLength(long? contentLength, int expected, string archive)
    {
        if (contentLength is not { } declared || declared == expected)
            return;

        throw declared < expected
            ? Truncated(archive, declared, expected)
            : Invalid(archive, $"the body is {declared.ToString(CultureInfo.InvariantCulture)} bytes, longer than its {expected.ToString(CultureInfo.InvariantCulture)}-byte Content-Range");
    }

    /// <summary>The failure of a body of <paramref name="received"/> bytes for a range of <paramref name="expected"/>.</summary>
    public static PMTilesRemoteException Truncated(string archive, long received, int expected, Exception? inner = null) =>
        new(PMTilesRemoteFailure.Truncated,
            string.Create(CultureInfo.InvariantCulture, $"The remote PMTiles archive '{archive}' answered {received} of the {expected} bytes its Content-Range announces (truncated)."),
            innerException: inner);

    public static PMTilesRemoteException Invalid(string archive, string why) =>
        new(PMTilesRemoteFailure.InvalidContentRange, $"The remote PMTiles archive '{archive}' answered a range that can't be read: {why}.");

    private static string Range(ulong first, ulong last) => string.Create(CultureInfo.InvariantCulture, $"{first}-{last}");
}
