using System.Text.Json;
using GeoAssets.Core.Services;
using WireMock.ResponseBuilders;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>Responses the WireMock stubs answer with (XD01-529): the deterministic payloads and the injected faults.</summary>
internal static class WireStubs
{
    /// <summary>
    /// The timeout of the hosts' named <c>GeoAssetsServer</c> client in these tests (a host's own is 100 s), in every case
    /// but a <see cref="WireFault.SlowPastTimeout"/> one: generous, so a round trip or a fault answered slowly on a loaded
    /// machine is never cut off by it (XD01-563).
    /// </summary>
    public static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The client's timeout in a <see cref="WireFault.SlowPastTimeout"/> case, the only one asserting a timeout: short, yet
    /// well above a loaded round trip of the healthy requests the case sends before the slow one.
    /// </summary>
    public static readonly TimeSpan SlowCaseClientTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How long a <see cref="WireFault.SlowPastTimeout"/> answer is held back: three times <see cref="SlowCaseClientTimeout"/>.</summary>
    public static readonly TimeSpan SlowDelay = TimeSpan.FromSeconds(15);

    public const string HtmlErrorPage = "<!DOCTYPE html><html><head><title>502 Bad Gateway</title></head><body><h1>Bad Gateway</h1></body></html>";

    public static IResponseBuilder Json(object? value, int status = 200) =>
        Response.Create()
            .WithStatusCode(status)
            .WithHeader("Content-Type", "application/json; charset=utf-8")
            .WithBody(JsonSerializer.Serialize(value, GeoJsonSerializer.Options));

    public static IResponseBuilder RawJson(string json, int status = 200) =>
        Response.Create()
            .WithStatusCode(status)
            .WithHeader("Content-Type", "application/json; charset=utf-8")
            .WithBody(json);

    public static IResponseBuilder Xml(string xml, int status = 200) =>
        Response.Create()
            .WithStatusCode(status)
            .WithHeader("Content-Type", "text/xml; charset=utf-8")
            .WithBody(xml);

    public static IResponseBuilder Status(int status) => Response.Create().WithStatusCode(status);

    /// <summary>The client timeout of a case injecting <paramref name="fault"/>: <see cref="SlowCaseClientTimeout"/> for
    /// <see cref="WireFault.SlowPastTimeout"/>, else <see cref="ClientTimeout"/>.</summary>
    public static TimeSpan ClientTimeoutFor(WireFault fault) =>
        fault == WireFault.SlowPastTimeout ? SlowCaseClientTimeout : ClientTimeout;

    /// <summary>
    /// How many requests <paramref name="sent"/> counts once at least one is counted — WireMock logs a request only once it
    /// answered it, so a <see cref="WireFault.SlowPastTimeout"/> request appears <see cref="SlowDelay"/> after it arrived —
    /// or 0 when none is within <see cref="SlowDelay"/> and a margin.
    /// </summary>
    public static async Task<int> CountSentAsync(Func<int> sent)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (sent() == 0 && waited.Elapsed < SlowDelay + TimeSpan.FromSeconds(3))
            await Task.Delay(50);
        return sent();
    }

    /// <summary>
    /// The response of <paramref name="fault"/> for an endpoint answering <paramref name="okBody"/> as
    /// <paramref name="okContentType"/> when healthy. <see cref="WireFault.ConnectionReset"/> has no response: it is
    /// <see cref="ResettingFront"/>'s.
    /// </summary>
    public static IResponseBuilder Fault(WireFault fault, string okBody = "[]", string okContentType = "application/json; charset=utf-8") =>
        fault switch
        {
            WireFault.TooManyRequests => Response.Create()
                .WithStatusCode(429)
                .WithHeader("Retry-After", "2")
                .WithHeader("Content-Type", "application/problem+json")
                .WithBody("""{"title":"Too many requests","status":429,"code":"rate-limit.exceeded"}"""),
            WireFault.BadGateway => Status(502),
            WireFault.GatewayTimeout => Status(504),
            WireFault.SlowPastTimeout => Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", okContentType)
                .WithBody(okBody)
                .WithDelay(SlowDelay),
            WireFault.TruncatedResponse => Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", okContentType)
                .WithFault(FaultType.MALFORMED_RESPONSE_CHUNK),
            WireFault.MalformedBody => Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", okContentType)
                .WithBody(okBody.Length > 1 ? okBody[..(okBody.Length / 2)] : "{"),
            WireFault.WrongContentType => Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", "text/html; charset=utf-8")
                .WithBody(HtmlErrorPage),
            WireFault.ConnectionReset => throw new ArgumentException("A connection reset is ResettingFront's, not a response.", nameof(fault)),
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null),
        };
}
