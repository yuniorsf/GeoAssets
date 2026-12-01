using System.Net;
using System.Text;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// An <see cref="HttpMessageHandler"/> for the style drawer's REST tests (XD01-506): records each request with its body read
/// while it is sent (the clients dispose their requests), and answers <see cref="Respond"/> (which may throw).
/// </summary>
internal sealed class RecordingHttpHandler : HttpMessageHandler
{
    internal sealed record Sent(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string? Body, CancellationToken Ct);

    public List<Sent> Requests { get; } = [];

    public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.OK);

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        Requests.Add(new Sent(request.Method, request.RequestUri!, headers, body, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        return Respond(request);
    }
}
