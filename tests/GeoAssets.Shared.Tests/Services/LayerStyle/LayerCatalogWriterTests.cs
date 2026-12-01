using System.Net;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-506 — <see cref="LayerCatalogWriter"/>: for a server source the plan's writes are awaited one by one over the
/// <c>GeoAssetsServer</c> client — layers, then rules, then deletions — and only then repeated through the provider (so its
/// cached catalog has them); a refusal stops the rest and the mirror; any other source is written through its provider alone.
/// </summary>
public sealed class LayerCatalogWriterTests : IDisposable
{
    private readonly StyleFixtures _f = new();
    private readonly RecordingHttpHandler _handler = new();
    private readonly RecordingHttpClientFactory _factory;
    private readonly LayerCatalogWriter _sut;

    public LayerCatalogWriterTests()
    {
        _factory = new RecordingHttpClientFactory(_handler);
        _sut = new LayerCatalogWriter(_factory);
    }

    public void Dispose() => _handler.Dispose();

    private LayerCatalogPromotionPlan PlanFor(LayerStyleSource source)
    {
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, source.Rules);
        draft.Rules.Single(r => r.RuleId == _f.SteelRule.Id).Style.Color = "#00ff00";
        draft.Rules.Single(r => r.RuleId == _f.WoodRule.Id).PriorityOverride = 9;
        return LayerCatalogPromotion.Plan(source, draft);
    }

    [Fact]
    public async Task WriteAsync_AServerSource_WritesLayersRulesThenDeletes_InOrder_ThenMirrorsThroughTheProvider()
    {
        var inner = _f.Catalog();
        var source = _f.KernelSource(inner);
        var plan = PlanFor(source);
        var layersSeenByServer = new List<int>();
        _handler.Respond = _ =>
        {
            layersSeenByServer.Add(inner.GetLayers().Count);
            return new HttpResponseMessage(HttpStatusCode.Created);
        };
        await _sut.WriteAsync(source, plan, CancellationToken.None);

        _factory.Names.Should().OnlyContain(n => n == RestAttributeClassificationClient.HttpClientName);
        var newLayer = plan.AddLayers.Should().ContainSingle().Subject;
        plan.AddRules.Should().HaveCount(2);
        _handler.Requests.Select(r => (r.Method.Method, r.Uri.AbsoluteUri)).Should().Equal(
            ("POST", "https://gw.example/api/geoassets/layers"),
            ("POST", "https://gw.example/api/geoassets/layer-rules"),
            ("POST", "https://gw.example/api/geoassets/layer-rules"),
            ("DELETE", $"https://gw.example/api/geoassets/layer-rules/{plan.DeleteRuleIds[0]:D}"),
            ("DELETE", $"https://gw.example/api/geoassets/layer-rules/{plan.DeleteRuleIds[1]:D}"));
        layersSeenByServer.Should().OnlyContain(c => c == 2, "the provider is written only after the server took every write");
        using (var layerBody = JsonDocument.Parse(_handler.Requests[0].Body!))
            layerBody.RootElement.GetProperty("id").GetGuid().Should().Be(newLayer.Id);
        using (var ruleBody = JsonDocument.Parse(_handler.Requests[1].Body!))
            ruleBody.RootElement.GetProperty("id").GetGuid().Should().Be(plan.AddRules[0].Id);

        inner.GetLayers().Select(l => l.Id).Should().Contain(newLayer.Id);
        inner.GetLayerRules(_f.Pole.Id).Select(r => r.Id).Should().BeEquivalentTo(plan.AddRules.Select(r => r.Id));
    }

    [Fact]
    public async Task WriteAsync_ARefusal_Throws_StopsTheRest_AndNeverMirrors()
    {
        var inner = _f.Catalog();
        var source = _f.KernelSource(inner);
        var plan = PlanFor(source);
        _handler.Respond = r => new HttpResponseMessage(
            r.RequestUri!.AbsolutePath.EndsWith("/layer-rules", StringComparison.Ordinal) ? HttpStatusCode.Forbidden : HttpStatusCode.OK);

        var act = () => _sut.WriteAsync(source, plan, CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>();
        _handler.Requests.Should().HaveCount(2, "the layer was written, the first rule refused, nothing after it sent");
        inner.GetLayers().Should().HaveCount(2);
        inner.GetLayerRules(_f.Pole.Id).Select(r => r.Id).Should().BeEquivalentTo([_f.WoodRule.Id, _f.SteelRule.Id]);
    }

    [Fact]
    public async Task WriteAsync_ASourceWithNoServer_WritesThroughItsProviderAlone()
    {
        var inner = _f.Catalog();
        var source = _f.PlainSource(inner);
        var plan = PlanFor(source);

        await _sut.WriteAsync(source, plan, CancellationToken.None);

        _factory.Names.Should().BeEmpty();
        _handler.Requests.Should().BeEmpty();
        inner.GetLayers().Select(l => l.Id).Should().Contain(plan.AddLayers.Select(l => l.Id));
        inner.GetLayerRules(_f.Pole.Id).Select(r => r.Id).Should().BeEquivalentTo(plan.AddRules.Select(r => r.Id));
    }

    [Fact]
    public async Task WriteAsync_AnEmptyPlan_WritesNothing()
    {
        var inner = _f.Catalog();
        var source = _f.KernelSource(inner);

        await _sut.WriteAsync(source, new LayerCatalogPromotionPlan([], [], [], new Dictionary<Guid, Guid>()), CancellationToken.None);

        _factory.Names.Should().BeEmpty();
        inner.GetLayers().Should().HaveCount(2);
        inner.GetLayerRules(_f.Pole.Id).Should().HaveCount(2);
    }

    [Fact]
    public async Task WriteAsync_Cancelled_Throws_AndNeverMirrors()
    {
        var inner = _f.Catalog();
        var source = _f.KernelSource(inner);
        var plan = PlanFor(source);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => _sut.WriteAsync(source, plan, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        inner.GetLayers().Should().HaveCount(2);
    }

    [Fact]
    public async Task WriteAsync_NullArguments_Throw()
    {
        var source = _f.KernelSource();
        var plan = new LayerCatalogPromotionPlan(Array.Empty<Layer>(), Array.Empty<LayerRule>(), [], new Dictionary<Guid, Guid>());

        await FluentActions.Awaiting(() => _sut.WriteAsync(null!, plan, CancellationToken.None)).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => _sut.WriteAsync(source, null!, CancellationToken.None)).Should().ThrowAsync<ArgumentNullException>();
    }
}
