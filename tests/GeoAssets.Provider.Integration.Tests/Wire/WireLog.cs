using GeoAssets.Core.Interfaces;
using GeoAssets.Provider.Rest;
using WireMock.Logging;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>Reading WireMock's request log (XD01-529), and a provider's synchronous surface.</summary>
internal static class WireLog
{
    public static string Method(this ILogEntry entry) => Request(entry).Method;

    public static string Path(this ILogEntry entry) => Request(entry).Path;

    public static string? RawQuery(this ILogEntry entry) => Request(entry).RawQuery;

    /// <summary>The request's single value of header <paramref name="name"/>; null when it was not sent.</summary>
    public static string? Header(this ILogEntry entry, string name) =>
        Request(entry).Headers is { } headers && headers.TryGetValue(name, out var values) ? values.Single() : null;

    /// <summary>The request's single value of query parameter <paramref name="name"/>; null when it was not sent.</summary>
    public static string? Query(this ILogEntry entry, string name) =>
        Request(entry).Query is { } query && query.TryGetValue(name, out var values) ? values.Single() : null;

    /// <summary>The entry as its synchronous <see cref="IAssetProvider"/> surface: <c>GetById</c> answers what is held here,
    /// <c>Update</c> is the fire-and-forget (kernel) or background-confirmed (silo) write.</summary>
    public static IAssetProvider AsSync(this RestAssetProvider provider) => provider;

    private static WireMock.IRequestMessage Request(ILogEntry entry) =>
        entry.RequestMessage ?? throw new InvalidOperationException("A log entry without its request.");
}
