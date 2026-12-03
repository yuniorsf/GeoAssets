using System.Globalization;
using System.Net;
using System.Text.Json;

namespace GeoAssets.Provider.Rest;

/// <summary>
/// The REST provider's boundary translation (XD01-545): a GeoAssets server's transport, timeout and parse failures become
/// the <see cref="InvalidOperationException"/> <see cref="Core.Interfaces.IProviderPlugin.CreateAsync"/> promises — its
/// message naming the server and the kind of failure (rate-limited, unavailable, timed out, refused, invalid response),
/// the original exception its <see cref="Exception.InnerException"/>. A caller's own cancellation is never translated.
/// </summary>
internal static class RestProviderFailure
{
    private const string Connect = "Could not connect to the GeoAssets server at";
    private const string Viewport = "Could not load the features in view from the GeoAssets server at";

    /// <summary>Whether <paramref name="exception"/> is the server's or the wire's failure — a cancellation only when
    /// <paramref name="ct"/>, the caller's token, was not cancelled (the client's own timeout).</summary>
    public static bool IsTranslatable(Exception exception, CancellationToken ct) => exception switch
    {
        OperationCanceledException => !ct.IsCancellationRequested,
        HttpRequestException or IOException or JsonException or InvalidDataException => true,
        _ => false,
    };

    /// <summary>A connect's (<see cref="RestAssetProvider.InitializeAsync"/>) failure.</summary>
    public static InvalidOperationException OfConnect(Uri? endpoint, Exception exception) =>
        new($"{Connect} {endpoint}: {Reason(exception)}", exception);

    /// <summary>A viewport read's (<c>features/bounds</c>) failure.</summary>
    public static InvalidOperationException OfViewport(Uri? endpoint, Exception exception) =>
        new($"{Viewport} {endpoint}: {Reason(exception)}", exception);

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
            _ => "invalid response (not the JSON expected).",
        };
    }
}
