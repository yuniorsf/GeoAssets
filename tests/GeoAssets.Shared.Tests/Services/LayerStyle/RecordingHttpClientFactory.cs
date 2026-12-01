namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>An <see cref="IHttpClientFactory"/> handing out clients over one handler and recording the names asked for.</summary>
internal sealed class RecordingHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public List<string> Names { get; } = [];

    public HttpClient CreateClient(string name)
    {
        Names.Add(name);
        return new HttpClient(handler, disposeHandler: false);
    }
}
