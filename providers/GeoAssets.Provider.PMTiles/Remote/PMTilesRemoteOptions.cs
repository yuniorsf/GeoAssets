namespace GeoAssets.Provider.PMTiles.Remote;

/// <summary>
/// How the <c>pmtiles</c> plugin reads a remote archive (XD01-549). A host may register one (singleton); without one the
/// plugin uses <see cref="Default"/>.
/// <para>
/// The client is never the host's token-carrying <c>"GeoAssetsServer"</c> one: a remote archive may live on any origin,
/// and the default client has no handler that adds credentials, so no bearer token leaves the device for one. An archive
/// that needs authentication can't be read this way.
/// </para>
/// </summary>
public sealed class PMTilesRemoteOptions
{
    /// <summary>The default bound of one range request, headers and body.</summary>
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(30);

    private static readonly Lazy<HttpClient> SharedClient = new(
        () => new HttpClient { Timeout = Timeout.InfiniteTimeSpan },
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The shared anonymous client, each request bounded by <see cref="DefaultRequestTimeout"/>.</summary>
    public static PMTilesRemoteOptions Default { get; } = new();

    /// <summary>
    /// The client the range requests go through; <see langword="null"/> = one shared anonymous client (no credentials,
    /// no timeout of its own — <see cref="RequestTimeout"/> bounds each request).
    /// </summary>
    public HttpClient? HttpClient { get; init; }

    /// <summary>The bound of one range request, headers and body; past it the read fails with <see cref="PMTilesRemoteFailure.Timeout"/>.</summary>
    public TimeSpan RequestTimeout { get; init; } = DefaultRequestTimeout;

    /// <summary>The client to use: <see cref="HttpClient"/>, else the shared anonymous one.</summary>
    internal HttpClient Client => HttpClient ?? SharedClient.Value;
}
