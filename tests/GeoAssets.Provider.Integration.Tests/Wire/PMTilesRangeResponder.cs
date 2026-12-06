using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Types;
using WireMock.Util;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>
/// A WireMock server answering HTTP Range requests for one archive (XD01-549): a <c>GET</c> of <see cref="ArchivePath"/>
/// with <c>Range: bytes=a-b</c> is a <c>206</c> with that slice (clamped to the archive's end, as RFC 9110 says), its
/// <c>Content-Range</c>, <see cref="ETag"/> and <see cref="LastModified"/> (a range starting past the end is a <c>416</c>) —
/// unless <see cref="Fault"/> injects one. Every
/// request's <c>Range</c> (or none), <c>Accept-Encoding</c> and <c>Authorization</c> is kept in <see cref="Requests"/>.
/// </summary>
internal sealed class PMTilesRangeResponder : IDisposable
{
    public const string ArchivePath = "/packs/poles.pmtiles";

    private volatile byte[] _archive;
    private readonly WireMockServer _server = WireMockServer.Start();
    private readonly ConcurrentQueue<RangeRequest> _requests = new();

    public PMTilesRangeResponder(byte[] archive)
    {
        _archive = archive;
        _server.Given(Request.Create().WithPath(ArchivePath).UsingGet())
            .RespondWith(Response.Create().WithCallback(RespondAsync));
    }

    /// <summary>The archive's URL on the loopback server.</summary>
    public Uri Url => new(_server.Url + ArchivePath);

    /// <summary>The archive's bytes; replacing them (with a new <see cref="ETag"/>) is the archive replaced on the server (XD01-588).</summary>
    public byte[] Archive
    {
        get => _archive;
        set => _archive = value;
    }

    /// <summary>The fault every later answer injects.</summary>
    public RangeFault Fault { get; set; }

    public string ETag { get; set; } = "\"poles-v1\"";

    public DateTimeOffset LastModified { get; set; } = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The requests received, in order (a delayed answer's request is counted when it arrives).</summary>
    public IReadOnlyCollection<RangeRequest> Requests => _requests;

    public void Dispose()
    {
        _server.Stop();
        _server.Dispose();
    }

    private async Task<IResponseMessage> RespondAsync(IRequestMessage request)
    {
        var archive = _archive;
        var rangeHeader = Header(request, "Range");
        _requests.Enqueue(new RangeRequest(rangeHeader, Header(request, "Accept-Encoding"), Header(request, "Authorization")));

        switch (Fault)
        {
            case RangeFault.IgnoreRange:
                return Answer(200, archive);
            case RangeFault.NotSatisfiable:
                return Answer(416, [], ("Content-Range", string.Create(CultureInfo.InvariantCulture, $"bytes */{archive.Length}")));
            case RangeFault.Slow:
                await Task.Delay(WireStubs.SlowDelay);
                break;
        }

        if (rangeHeader is null || !RangeHeaderValue.TryParse(rangeHeader, out var range) || range.Ranges.Count != 1
            || range.Ranges.Single() is not { From: { } from, To: { } requestedTo })
        {
            return Answer(400, []);
        }

        if (from >= archive.Length)
            return Answer(416, [], ("Content-Range", string.Create(CultureInfo.InvariantCulture, $"bytes */{archive.Length}")));

        var to = Math.Min(requestedTo, archive.Length - 1);
        var slice = archive.AsSpan((int)from, (int)(to - from + 1)).ToArray();
        var contentRange = string.Create(CultureInfo.InvariantCulture, $"bytes {from}-{to}/{archive.Length}");
        return Fault switch
        {
            RangeFault.Truncated => Answer(206, slice[..(slice.Length / 2)], ("Content-Range", contentRange)),
            RangeFault.WrongContentRange => Answer(206, slice,
                ("Content-Range", string.Create(CultureInfo.InvariantCulture, $"bytes {from + 1}-{to + 1}/{archive.Length + 1}"))),
            _ => Answer(206, slice, ("Content-Range", contentRange)),
        };
    }

    private ResponseMessage Answer(int status, byte[] body, params (string Name, string Value)[] headers)
    {
        var all = new Dictionary<string, WireMockList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = new("application/vnd.pmtiles"),
            ["Accept-Ranges"] = new("bytes"),
            ["ETag"] = new(ETag),
            ["Last-Modified"] = new(LastModified.ToString("R", CultureInfo.InvariantCulture)),
        };
        foreach (var (name, value) in headers)
            all[name] = new WireMockList<string>(value);

        return new ResponseMessage
        {
            StatusCode = status,
            Headers = all,
            BodyData = new BodyData { BodyAsBytes = body, DetectedBodyType = BodyType.Bytes },
        };
    }

    private static string? Header(IRequestMessage request, string name) =>
        request.Headers is { } headers && headers.TryGetValue(name, out var values) ? string.Join(",", values) : null;
}
