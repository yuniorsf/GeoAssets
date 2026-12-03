namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>A fault a stubbed endpoint answers with (XD01-529). <see cref="WireStubs.Fault"/> builds each one.</summary>
internal enum WireFault
{
    /// <summary>429 with <c>Retry-After: 2</c> and a problem body.</summary>
    TooManyRequests,

    /// <summary>502 with an empty body.</summary>
    BadGateway,

    /// <summary>504 with an empty body.</summary>
    GatewayTimeout,

    /// <summary>A 200 answered well past the client's timeout in such a case (<see cref="WireStubs.SlowCaseClientTimeout"/>).</summary>
    SlowPastTimeout,

    /// <summary>The TCP connection reset (RST) as soon as the request head arrives — <see cref="ResettingFront"/>.</summary>
    ConnectionReset,

    /// <summary>A 200 whose status line and headers arrive, then garbage, then the connection closes (WireMock's
    /// <c>MALFORMED_RESPONSE_CHUNK</c>): the client reads the garbage as the body.</summary>
    TruncatedResponse,

    /// <summary>A 200 <c>application/json</c> (or <c>text/xml</c> for an XML endpoint) whose body is cut off mid-document.</summary>
    MalformedBody,

    /// <summary>A 200 <c>text/html</c> error page where JSON or XML was expected.</summary>
    WrongContentType,
}
