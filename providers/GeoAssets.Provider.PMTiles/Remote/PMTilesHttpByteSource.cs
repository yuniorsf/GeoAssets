using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace GeoAssets.Provider.PMTiles.Remote;

/// <summary>
/// A remote archive's bytes over HTTP Range requests (XD01-549): every read is one <c>GET</c> with
/// <c>Range: bytes=a-b</c> and <c>Accept-Encoding: identity</c>, bounded by the request timeout (headers and body).
/// <para>
/// Only a <c>206 Partial Content</c> is read, and only when its <c>Content-Range</c> is the requested range of an archive of
/// known length (<see cref="PMTilesRangeResponse"/>), its body unencoded and exactly that long. A server that ignores
/// <c>Range</c> and answers <c>200</c> is <b>refused</b> (<see cref="PMTilesRemoteFailure.RangeIgnored"/>), its body never
/// read: a remote archive is typically gigabytes, and reading it whole is an import, not a range read. A <c>416</c>, a
/// truncated or over-long body and any other status fail too, each with its <see cref="PMTilesRemoteFailure"/>.
/// </para>
/// <para>
/// The first answer's <c>ETag</c>, <c>Last-Modified</c> and complete length identify the archive; a later answer carrying
/// a different one means the archive was replaced mid-read (<see cref="PMTilesRemoteFailure.ArchiveChanged"/>) — its
/// directories no longer describe its bytes. The caller's cancellation is an <see cref="OperationCanceledException"/>
/// as it is; a request outliving the timeout is <see cref="PMTilesRemoteFailure.Timeout"/>. The client is the caller's
/// and is not disposed here.
/// </para>
/// </summary>
internal sealed class PMTilesHttpByteSource : IPMTilesByteSource
{
    private readonly Uri _url;
    private readonly HttpClient _http;
    private readonly TimeSpan _requestTimeout;
    private PMTilesRemoteIdentity? _identity;

    public PMTilesHttpByteSource(Uri url, HttpClient http, TimeSpan requestTimeout)
    {
        _url = url;
        _http = http;
        _requestTimeout = requestTimeout;
        DisplayName = PMTilesRemoteLocation.Redact(url);
    }

    public string Location => _url.OriginalString;

    public string DisplayName { get; }

    public long Length => Identity.Length;

    /// <summary>The archive as its head's answer identified it (XD01-588: what a keyed source's tile URL version hashes).</summary>
    internal PMTilesRemoteIdentity Identity => Volatile.Read(ref _identity)
                                               ?? throw new InvalidOperationException("The remote archive's identity is known once its head was read.");

    public Task<byte[]> ReadHeadAsync(int maxLength, CancellationToken ct) => ReadRangeAsync(0, maxLength, head: true, ct);

    public Task<byte[]> ReadAsync(ulong offset, int length, CancellationToken ct) =>
        length == 0 ? Task.FromResult(Array.Empty<byte>()) : ReadRangeAsync(offset, length, head: false, ct);

    public void Dispose()
    {
    }

    private async Task<byte[]> ReadRangeAsync(ulong offset, int length, bool head, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_requestTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _url);
            request.Headers.Range = new RangeHeaderValue((long)offset, checked((long)offset + length - 1));
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            var served = CheckResponse(response, offset, length, head);
            return await ReadBodyAsync(response.Content, served.BodyLength, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new PMTilesRemoteException(
                PMTilesRemoteFailure.Timeout,
                string.Create(CultureInfo.InvariantCulture, $"The remote PMTiles archive '{DisplayName}' didn't answer within {_requestTimeout.TotalSeconds:0.#} s."),
                innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new PMTilesRemoteException(
                PMTilesRemoteFailure.Unreachable,
                $"The remote PMTiles archive '{DisplayName}' can't be reached: {ex.Message}",
                ex.StatusCode,
                ex);
        }
    }

    private PMTilesServedRange CheckResponse(HttpResponseMessage response, ulong offset, int length, bool head)
    {
        switch (response.StatusCode)
        {
            case HttpStatusCode.PartialContent:
                break;
            case HttpStatusCode.OK:
                throw new PMTilesRemoteException(
                    PMTilesRemoteFailure.RangeIgnored,
                    $"The server of the remote PMTiles archive '{DisplayName}' ignored the Range request and answered the whole archive (200): " +
                    "a remote archive is read only from a server that answers byte ranges (206 Partial Content).",
                    response.StatusCode);
            case HttpStatusCode.RequestedRangeNotSatisfiable:
                throw new PMTilesRemoteException(
                    PMTilesRemoteFailure.RangeNotSatisfiable,
                    $"The server of the remote PMTiles archive '{DisplayName}' can't serve the requested bytes (416, Content-Range '{Header(response.Content.Headers, "Content-Range")}').",
                    response.StatusCode);
            default:
                throw new PMTilesRemoteException(
                    PMTilesRemoteFailure.HttpStatus,
                    string.Create(CultureInfo.InvariantCulture, $"The server of the remote PMTiles archive '{DisplayName}' answered {(int)response.StatusCode} ({response.ReasonPhrase})."),
                    response.StatusCode);
        }

        if (response.Content.Headers.ContentEncoding.Any(e => !string.Equals(e, "identity", StringComparison.OrdinalIgnoreCase)))
            throw PMTilesRangeResponse.Invalid(DisplayName, $"the body is '{string.Join(", ", response.Content.Headers.ContentEncoding)}'-encoded, not the archive's bytes");

        var served = PMTilesRangeResponse.Validate(offset, length, head, Header(response.Content.Headers, "Content-Range"), DisplayName);
        CheckIdentity(new PMTilesRemoteIdentity(response.Headers.ETag?.ToString(), response.Content.Headers.LastModified, served.CompleteLength), head);
        PMTilesRangeResponse.CheckBodyLength(response.Content.Headers.ContentLength, served.BodyLength, DisplayName);
        return served;
    }

    private void CheckIdentity(PMTilesRemoteIdentity answered, bool head)
    {
        if (head && Volatile.Read(ref _identity) is null)
        {
            Volatile.Write(ref _identity, answered);
            return;
        }

        var opened = Volatile.Read(ref _identity)!;
        var changed = opened.Length != answered.Length ? "length"
            : opened.ETag is not null && answered.ETag is not null && !string.Equals(opened.ETag, answered.ETag, StringComparison.Ordinal) ? "ETag"
            : opened.LastModified is not null && answered.LastModified is not null && opened.LastModified != answered.LastModified ? "Last-Modified"
            : null;
        if (changed is not null)
        {
            throw new PMTilesRemoteException(
                PMTilesRemoteFailure.ArchiveChanged,
                $"The remote PMTiles archive '{DisplayName}' was replaced while it was read (its {changed} changed): reopen it.");
        }
    }

    private async Task<byte[]> ReadBodyAsync(HttpContent content, int expected, CancellationToken ct)
    {
        var buffer = new byte[expected];
        var filled = 0;
        try
        {
            var body = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                while (filled < expected)
                {
                    var read = await body.ReadAsync(buffer.AsMemory(filled), ct).ConfigureAwait(false);
                    if (read == 0)
                        throw PMTilesRangeResponse.Truncated(DisplayName, filled, expected);
                    filled += read;
                }

                if (content.Headers.ContentLength is null && await body.ReadAsync(new byte[1], ct).ConfigureAwait(false) > 0)
                    throw PMTilesRangeResponse.Invalid(DisplayName, "the body is longer than its Content-Range");
            }
        }
        catch (IOException ex) when (ex is not PMTilesRemoteException)
        {
            throw PMTilesRangeResponse.Truncated(DisplayName, filled, expected, ex);
        }

        return buffer;
    }

    private static string? Header(HttpContentHeaders headers, string name) =>
        headers.NonValidated.TryGetValues(name, out var values) ? string.Join(",", values) : null;
}
