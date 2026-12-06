using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Provider.Rest;
using GeoAssets.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Xunit;

namespace GeoAssets.Web.Tests.Map;

/// <summary>
/// XD01-586 — the Web's kernel REST entry behind the framework <see cref="AuthorizationMessageHandler"/>, the user's
/// session ending after the map loaded: an edit, a create and a delete the handler can't get a token for
/// (<see cref="AccessTokenNotAvailableException"/>) are rolled back — a feature <c>GetAll</c> handed out and edited in place
/// to the catalog's version — and reported once as <see cref="FeatureWriteOutcome.NotSent"/>, which the map's notice
/// (<see cref="WriteRejectionNotice"/>) tells apart from a refusal.
/// </summary>
public sealed class KernelEntryUnsentEditTests
{
    private const string Kernel = "http://localhost:8090/api/geoassets";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly GeoPoint Saved = new(-38.5, -12.9);
    private static readonly GeoPoint Moved = new(-38.6, -13.0);

    [Theory]
    [InlineData(FeatureWriteKind.Add)]
    [InlineData(FeatureWriteKind.Update)]
    [InlineData(FeatureWriteKind.Delete)]
    public async Task A_write_without_a_token_is_rolled_back_and_reported_once_as_not_sent(FeatureWriteKind kind)
    {
        var (provider, map, session, sent) = await ConnectAsync();
        var rejected = new TaskCompletionSource<FeatureWriteRejectedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rejections = 0;
        provider.WriteRejected += (_, e) =>
        {
            Interlocked.Increment(ref rejections);
            rejected.TrySetResult(e);
        };
        var feature = map.GetAll().Single();
        session.End();

        switch (kind)
        {
            case FeatureWriteKind.Add:
                map.Add(new GeoFeature { Id = "n1", Geometry = Moved, Properties = { Name = "New pole" } });
                break;
            case FeatureWriteKind.Update:
                feature.Geometry = Moved;
                feature.Properties.Name = "Moved";
                map.Update(feature);
                break;
            default:
                map.Delete("p1");
                break;
        }
        var e = await rejected.Task.WaitAsync(Timeout);
        await Task.Delay(100);

        e.Kind.Should().Be(kind);
        e.Result.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.NotSent));
        rejections.Should().Be(1);
        sent.Should().OnlyContain(r => r.Method == HttpMethod.Get, "nothing reached the server without a token");
        map.GetById("n1").Should().BeNull();
        var restored = map.GetById("p1")!;
        restored.Properties.Name.Should().Be("Pole 1");
        ((GeoPoint)restored.Geometry!).Coordinates.Should().Equal(Saved.Coordinates);
    }

    [Theory]
    [InlineData(FeatureWriteOutcome.NotSent, null, WriteRejectionNotice.NotSentKey)]
    [InlineData(FeatureWriteOutcome.NotSent, "ignored", WriteRejectionNotice.NotSentKey)]
    [InlineData(FeatureWriteOutcome.Forbidden, "Not in your organization.", "map.writeRejectedReason:Not in your organization.")]
    [InlineData(FeatureWriteOutcome.Failed, null, WriteRejectionNotice.RefusedKey)]
    [InlineData(FeatureWriteOutcome.Rejected, " ", WriteRejectionNotice.RefusedKey)]
    public void The_maps_notice_tells_a_write_not_sent_apart_from_a_refusal(FeatureWriteOutcome outcome, string? reason, string expected)
    {
        WriteRejectionNotice.TextOf(new FeatureWriteResult(outcome, null, reason), new KeyLocalizer()).Should().Be(expected);
    }

    /// <summary>The kernel's entry over a server holding one pole, its client behind the framework authorization handler.</summary>
    private static async Task<(RestAssetProvider Writer, IAssetProvider Map, Session Session, List<HttpRequestMessage> Sent)> ConnectAsync()
    {
        var catalog = JsonSerializer.Serialize(
            new[] { new GeoFeature { Id = "p1", Geometry = Saved, Properties = { Name = "Pole 1" } } }, GeoJsonSerializer.Options);
        var sent = new List<HttpRequestMessage>();
        var server = new RespondingHandler(request =>
        {
            lock (sent) sent.Add(request);
            var body = request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/features", StringComparison.Ordinal)
                ? catalog
                : "[]";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        });
        var session = new Session();
        var authorization = new AuthorizationMessageHandler(session, new FakeNavigation()) { InnerHandler = server };
        authorization.ConfigureHandler(authorizedUrls: [Kernel], scopes: ["api://kernel/access_as_user"]);
        var provider = (RestAssetProvider)await new RestProviderFactory(new SingleClientFactory(authorization)).CreateAsync(Kernel, tenantDomain: null);
        return (provider, provider, session, sent);
    }

    /// <summary>The signed-in user's tokens, until <see cref="End"/>: then none can be acquired without a redirect.</summary>
    private sealed class Session : IAccessTokenProvider
    {
        private volatile bool _ended;

        public void End() => _ended = true;

        public ValueTask<AccessTokenResult> RequestAccessToken() => RequestAccessToken(new AccessTokenRequestOptions());

        public ValueTask<AccessTokenResult> RequestAccessToken(AccessTokenRequestOptions options) =>
            ValueTask.FromResult(_ended
                ? new AccessTokenResult(AccessTokenResultStatus.RequiresRedirect, null!, "authentication/login", null)
                // Already expiring, so the handler asks again for every request.
                : new AccessTokenResult(AccessTokenResultStatus.Success, new AccessToken { Value = "token", Expires = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero) }, null, null));
    }

    private sealed class FakeNavigation : NavigationManager
    {
        public FakeNavigation() => Initialize("http://localhost:8080/", "http://localhost:8080/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    private sealed class KeyLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;

        public string GetString(string key, params object[] args) => $"{key}:{string.Join(",", args)}";

        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    private sealed class RespondingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
