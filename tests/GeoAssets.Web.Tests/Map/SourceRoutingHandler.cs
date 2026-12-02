using System.Net;
using System.Text;
using GeoAssets.Core.Providers;

namespace GeoAssets.Web.Tests.Map;

/// <summary>
/// Answers <c>selection/resolve</c> per source — the <see cref="TenantDomain.Header"/> value, <c>""</c> for the kernel —
/// with <see cref="Responses"/> (default: no id), recording each request's source, body and token. With
/// <see cref="HoldUntil"/> set, no answer is given before that many requests arrived (so a failing source can't cancel one
/// that hasn't been sent yet); <see cref="Gate"/>, when set, further holds every successful answer until it completes.
/// A wait the request's token ends is recorded in <see cref="Cancelled"/>.
/// </summary>
internal sealed class SourceRoutingHandler : HttpMessageHandler
{
    private readonly Lock _lock = new();
    private readonly List<(int Count, TaskCompletionSource Signal)> _waiters = [];

    public Dictionary<string, (HttpStatusCode Status, string Body)> Responses { get; } = new(StringComparer.Ordinal);
    public List<(string Source, string Body)> Requests { get; } = [];
    public List<CancellationToken> Tokens { get; } = [];
    public List<string> Cancelled { get; } = [];
    public int HoldUntil { get; set; }
    public TaskCompletionSource? Gate { get; set; }

    public static string Ids(params string[] ids) =>
        $$"""{"featureIds":[{{string.Join(",", ids.Select(id => $"\"{id}\""))}}],"count":{{ids.Length}}}""";

    public static string Problem(string code, int status, string extra = "") =>
        $$"""{"type":"urn:geoassets:problem:{{code}}","title":"t","status":{{status}},"code":"{{code}}","detail":"d"{{(extra.Length == 0 ? "" : "," + extra)}}}""";

    /// <summary>Completes once <paramref name="count"/> requests have arrived.</summary>
    public Task Arrived(int count)
    {
        lock (_lock)
        {
            if (Requests.Count >= count) return Task.CompletedTask;
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((count, signal));
            return signal.Task;
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var source = request.Headers.TryGetValues(TenantDomain.Header, out var values) ? string.Join(",", values) : "";
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(CancellationToken.None);
        lock (_lock)
        {
            Requests.Add((source, body));
            Tokens.Add(cancellationToken);
            foreach (var waiter in _waiters.Where(w => Requests.Count >= w.Count).ToList())
            {
                _waiters.Remove(waiter);
                waiter.Signal.SetResult();
            }
        }

        var (status, responseBody) = Responses.TryGetValue(source, out var configured) ? configured : (HttpStatusCode.OK, Ids());
        try
        {
            if (HoldUntil > 0) await Arrived(HoldUntil).WaitAsync(cancellationToken);
            if (status == HttpStatusCode.OK && Gate is { } gate) await gate.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            lock (_lock) Cancelled.Add(source);
            throw;
        }

        var mediaType = status == HttpStatusCode.OK ? "application/json" : "application/problem+json";
        return new HttpResponseMessage(status) { Content = new StringContent(responseBody, Encoding.UTF8, mediaType) };
    }
}
