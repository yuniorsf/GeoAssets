using System.Net.Http;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services;

namespace GeoAssets.MAUI.Services.FieldWork;

/// <summary>
/// XD01-668: the pole a census is taken on. The kernel's answer comes first; when the kernel can't be reached (no
/// response, a 5xx, a timeout — never the caller's own cancellation) the pole is the one the map holds
/// (<see cref="FeatureEditing.FindAsync"/> over the active entry: an offline map pack, or what a REST entry loaded while
/// online — the source the map's <i>Pole census</i> item already offers it from, XD01-642), so a census can start
/// offline. The kernel's "no such pole" (404) is final: no local copy replaces it.
/// </summary>
internal sealed class PoleCensusPoleLookup(IGeoCoreClient kernel, IAssetProvider assets)
{
    public async Task<PoleCensusPoleLookupResult> LookupAsync(string poleId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(poleId);

        try
        {
            var pole = await kernel.GetFeatureByIdAsync(poleId, ct).ConfigureAwait(true);
            return pole is null
                ? new PoleCensusPoleLookupResult(null, PoleCensusPoleLookupOutcome.NotFound)
                : new PoleCensusPoleLookupResult(pole, PoleCensusPoleLookupOutcome.Found);
        }
        catch (Exception ex) when (IsUnreachable(ex, ct))
        {
            var local = await FindLocallyAsync(poleId, ct).ConfigureAwait(true);
            return local is null
                ? new PoleCensusPoleLookupResult(null, PoleCensusPoleLookupOutcome.Unavailable)
                : new PoleCensusPoleLookupResult(local, PoleCensusPoleLookupOutcome.FoundLocally);
        }
        catch (Exception ex) when (ex is HttpRequestException or UnauthorizedAccessException)
        {
            return new PoleCensusPoleLookupResult(null, PoleCensusPoleLookupOutcome.Failed);
        }
    }

    private async Task<GeoFeature?> FindLocallyAsync(string poleId, CancellationToken ct)
    {
        try
        {
            return await FeatureEditing.FindAsync(assets, poleId, ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsUnreachable(ex, ct))
        {
            return null;
        }
    }

    /// <summary>
    /// No answer from the server: a request that got no response or a 5xx (anywhere in the chain — a token
    /// acquisition wraps its own), or a timeout while the caller still wants the result.
    /// </summary>
    internal static bool IsUnreachable(Exception exception, CancellationToken ct)
    {
        if (exception is OperationCanceledException or TimeoutException)
            return !ct.IsCancellationRequested;

        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is HttpRequestException http)
                return http.StatusCode is null || (int)http.StatusCode >= 500;
        }

        return false;
    }
}
