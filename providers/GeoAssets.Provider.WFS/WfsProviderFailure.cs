using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Xml;

namespace GeoAssets.Provider.WFS;

/// <summary>
/// The WFS provider's boundary translation (XD01-545): a WFS service's transport, timeout and parse failures become the
/// <see cref="InvalidOperationException"/> <see cref="Core.Interfaces.IProviderPlugin.CreateAsync"/> promises — its message
/// naming the service, the operation and the kind of failure (rate-limited, unavailable, timed out, refused, invalid
/// response — an answer <see cref="WfsResponse"/> refuses too, XD01-547), the original exception its
/// <see cref="Exception.InnerException"/>. A caller's own cancellation is never translated.
/// </summary>
internal static class WfsProviderFailure
{
    /// <summary>Whether <paramref name="exception"/> is the service's or the wire's failure — a cancellation only when
    /// <paramref name="ct"/>, the caller's token, was not cancelled (the client's own timeout).</summary>
    public static bool IsTranslatable(Exception exception, CancellationToken ct) => exception switch
    {
        OperationCanceledException => !ct.IsCancellationRequested,
        HttpRequestException or IOException or JsonException or XmlException or InvalidDataException => true,
        _ => false,
    };

    /// <summary>The failure of <paramref name="operation"/> (<c>GetCapabilities</c>, <c>GetFeature</c>) on the service at
    /// <paramref name="endpoint"/>.</summary>
    public static InvalidOperationException Of(string operation, Uri? endpoint, Exception exception) =>
        new($"The WFS service at {endpoint} failed {operation}: {Reason(exception)}", exception);

    private static string Reason(Exception exception)
    {
        if (exception is HttpRequestException { StatusCode: { } status })
        {
            var code = (int)status;
            return status switch
            {
                HttpStatusCode.TooManyRequests => string.Create(CultureInfo.InvariantCulture, $"rate-limited (HTTP {code}); try again in a moment."),
                HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => string.Create(CultureInfo.InvariantCulture, $"timed out (HTTP {code})."),
                _ when code >= 500 => string.Create(CultureInfo.InvariantCulture, $"unavailable (HTTP {code})."),
                _ => string.Create(CultureInfo.InvariantCulture, $"refused the request (HTTP {code})."),
            };
        }

        return exception switch
        {
            HttpRequestException or IOException => "unavailable (the connection failed).",
            OperationCanceledException => "timed out waiting for an answer.",
            XmlException => "invalid response (not well-formed XML).",
            InvalidDataException => $"invalid response. {exception.Message}",
            _ => "invalid response (not the GeoJSON expected).",
        };
    }
}
