using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;
using GeoAssets.Provider.Rest;
using GeoAssets.Shared.Services;
using Xunit;

namespace GeoAssets.Web.Tests.Map;

/// <summary>
/// XD01-548 — the Web's kernel REST entry under the map's editing path, as <c>MapContainer.OnFeatureEditedFromJs</c>, the
/// asset form and <c>MapWorkspace</c>'s delete use it: <see cref="FeatureEditing"/> offers every tool on it, the feature it
/// finds is the entry's own instance, edited in place and written through the synchronous <see cref="IAssetProvider"/>
/// members; a write the kernel refuses is rolled back (the feature events the map redraws from raised again) and reported
/// through <see cref="IConfirmedFeatureWriter.WriteRejected"/> — what <c>MapWorkspace</c> shows over the map — and an
/// accepted one is kept.
/// </summary>
public sealed class KernelEntryConfirmedEditingTests
{
    private const string Kernel = "http://localhost:8090/api/geoassets";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly GeoPoint Saved = new(-38.5, -12.9);
    private static readonly GeoPoint Moved = new(-38.6, -13.0);

    [Fact]
    public async Task The_kernels_entry_offers_every_editing_tool_and_keeps_its_capabilities()
    {
        var provider = await ConnectAsync(_ => HttpStatusCode.OK);

        FeatureEditing.CanEdit(provider.Map).Should().BeTrue();
        FeatureEditing.CanDelete(provider.Map).Should().BeTrue();
        provider.Writer.RenderCapabilities.Should()
            .HaveFlag(ProviderRenderCapabilities.InteractiveEditing).And.HaveFlag(ProviderRenderCapabilities.VectorImport);
    }

    [Fact]
    public async Task A_refused_geometry_edit_is_rolled_back_and_reported_with_the_servers_reason()
    {
        var provider = await ConnectAsync(request => request.Method == HttpMethod.Put ? HttpStatusCode.Forbidden : HttpStatusCode.OK);
        var rejected = RejectionOf(provider.Writer);
        var redrawn = new List<GeoFeature>();
        provider.Map.FeatureUpdated += (_, f) => redrawn.Add(f);

        var feature = await FeatureEditing.FindAsync(provider.Map, "p1");
        feature.Should().BeSameAs(provider.Map.GetById("p1"), "the map edits the entry's own instance");
        feature!.Geometry = Moved;
        provider.Map.Update(feature);
        var e = await rejected.Task.WaitAsync(Timeout);

        e.Result.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Forbidden, 403, "Not in your organization."));
        Coordinates(provider.Map.GetById("p1")!).Should().Equal(Saved.Coordinates);
        redrawn.Select(Coordinates).Should().BeEquivalentTo(
            new[] { Moved.Coordinates, Saved.Coordinates }, o => o.WithStrictOrdering(),
            "the edit is drawn at once, then the saved geometry again");
    }

    [Fact]
    public async Task A_refused_delete_puts_the_feature_back_and_is_reported()
    {
        var provider = await ConnectAsync(request => request.Method == HttpMethod.Delete ? HttpStatusCode.InternalServerError : HttpStatusCode.OK);
        var rejected = RejectionOf(provider.Writer);

        provider.Map.Delete("p1");
        var e = await rejected.Task.WaitAsync(Timeout);

        e.Kind.Should().Be(FeatureWriteKind.Delete);
        provider.Map.GetById("p1").Should().NotBeNull();
    }

    [Fact]
    public async Task An_accepted_edit_is_kept_and_nothing_is_reported()
    {
        var put = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = await ConnectAsync(request =>
        {
            if (request.Method == HttpMethod.Put) put.TrySetResult();
            return HttpStatusCode.OK;
        });
        var rejections = 0;
        provider.Writer.WriteRejected += (_, _) => rejections++;

        var feature = await FeatureEditing.FindAsync(provider.Map, "p1");
        feature!.Geometry = Moved;
        provider.Map.Update(feature);
        await put.Task.WaitAsync(Timeout);
        await Task.Delay(200);

        Coordinates(provider.Map.GetById("p1")!).Should().Equal(Moved.Coordinates);
        rejections.Should().Be(0);
    }

    private static double[] Coordinates(GeoFeature feature) => ((GeoPoint)feature.Geometry!).Coordinates;

    private static TaskCompletionSource<FeatureWriteRejectedEventArgs> RejectionOf(RestAssetProvider provider)
    {
        var rejected = new TaskCompletionSource<FeatureWriteRejectedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.WriteRejected += (_, e) => rejected.TrySetResult(e);
        return rejected;
    }

    /// <summary>The kernel's entry over a server holding one pole, answering every write with <paramref name="writeStatus"/>.</summary>
    private static async Task<KernelEntry> ConnectAsync(Func<HttpRequestMessage, HttpStatusCode> writeStatus)
    {
        var catalog = JsonSerializer.Serialize(
            new[] { new GeoFeature { Id = "p1", Geometry = Saved, Properties = { Name = "Pole 1" } } }, GeoJsonSerializer.Options);
        var handler = new RespondingHandler(request =>
        {
            if (request.Method == HttpMethod.Get)
                return Json(HttpStatusCode.OK, request.RequestUri!.AbsolutePath.EndsWith("/features", StringComparison.Ordinal) ? catalog : "[]");
            var status = writeStatus(request);
            return Json(status, status == HttpStatusCode.Forbidden ? """{"reason":"Not in your organization."}""" : "");
        });
        var factory = new RestProviderFactory(new SingleClientFactory(handler));
        var provider = (RestAssetProvider)await factory.CreateAsync(Kernel, tenantDomain: null);
        return new KernelEntry(provider, provider);
    }

    /// <summary>The kernel's entry: its confirmed writes, and the synchronous <see cref="IAssetProvider"/> members the map's
    /// components call.</summary>
    private sealed record KernelEntry(RestAssetProvider Writer, IAssetProvider Map);

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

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
