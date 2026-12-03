namespace GeoAssets.Testing.Telemetry;

/// <summary>A request a host received: its path and the W3C <c>traceparent</c> header it carried (<c>null</c> without one).</summary>
public sealed record IncomingTraceparent(string Path, string? Traceparent);
