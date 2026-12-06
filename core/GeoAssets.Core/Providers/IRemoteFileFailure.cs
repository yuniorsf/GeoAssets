using System.Net;

namespace GeoAssets.Core.Providers;

/// <summary>
/// A failure to read a file a provider reads in place over the network (XD01-588) — implemented by the exception that
/// reports it (the <c>pmtiles</c> reader's <c>PMTilesRemoteException</c>), so a client can say what went wrong in the
/// user's language without knowing the provider: its <see cref="FailureCode"/> names the message.
/// </summary>
public interface IRemoteFileFailure
{
    /// <summary>What went wrong, as a stable camelCase code (e.g. <c>rangeIgnored</c>, <c>timeout</c>).</summary>
    string FailureCode { get; }

    /// <summary>The server's status, when it answered one.</summary>
    HttpStatusCode? StatusCode { get; }
}
