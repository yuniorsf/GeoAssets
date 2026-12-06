using System.Net;
using GeoAssets.Core.Providers;

namespace GeoAssets.Provider.PMTiles.Remote;

/// <summary>
/// A remote PMTiles archive's server didn't answer a byte range read as it must (XD01-549): what went wrong is
/// <see cref="Reason"/>; the message names the archive by its URL without the query. Since XD01-588 it is Core's
/// <see cref="IRemoteFileFailure"/>, its <see cref="FailureCode"/> the reason in camelCase, so the connect form says it in
/// the user's language.
/// </summary>
public sealed class PMTilesRemoteException : IOException, IRemoteFileFailure
{
    public PMTilesRemoteException()
    {
    }

    public PMTilesRemoteException(string message) : base(message)
    {
    }

    public PMTilesRemoteException(string message, Exception innerException) : base(message, innerException)
    {
    }

    /// <summary>A failure of kind <paramref name="reason"/>.</summary>
    public PMTilesRemoteException(PMTilesRemoteFailure reason, string message, HttpStatusCode? statusCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Reason = reason;
        StatusCode = statusCode;
    }

    /// <summary>What went wrong.</summary>
    public PMTilesRemoteFailure Reason { get; }

    /// <summary>The server's status, when it answered one.</summary>
    public HttpStatusCode? StatusCode { get; }

    /// <inheritdoc />
    public string FailureCode => Reason switch
    {
        PMTilesRemoteFailure.RangeIgnored => "rangeIgnored",
        PMTilesRemoteFailure.RangeNotSatisfiable => "rangeNotSatisfiable",
        PMTilesRemoteFailure.InvalidContentRange => "invalidContentRange",
        PMTilesRemoteFailure.Truncated => "truncated",
        PMTilesRemoteFailure.ArchiveChanged => "archiveChanged",
        PMTilesRemoteFailure.Timeout => "timeout",
        PMTilesRemoteFailure.HttpStatus => "httpStatus",
        PMTilesRemoteFailure.Unreachable => "unreachable",
        _ => "unknown",
    };
}
