using System.Net;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Web.Services.Map;
using GeoAssets.Workflow.Rest;
using GeoAssets.Workflow.Targets;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static GeoAssets.Web.Tests.Map.SourceRoutingHandler;

namespace GeoAssets.Web.Tests.Map;

/// <summary>
/// XD01-513 — <see cref="RestMapSelectionResolver"/> over the kernel and the distributor silos the map shows: one
/// <c>selection/resolve</c> per source (<c>X-Tenant-Domain</c> for a silo, none for the kernel), the ids merged, all or
/// nothing, bounded by the ceiling across sources, and the layer scope's unselectable asset types left out.
/// </summary>
public sealed class RestMapSelectionResolverSourcesTests : IDisposable
{
    private const string Cemar = "cemar.local";
    private const string Coelba = "coelba.local";

    private static readonly AssetType Poles = new() { Id = Guid.Parse("00000000-0000-0000-0000-000000000004"), Name = "Poles" };
    private static readonly AssetType Lines = new() { Id = Guid.Parse("fd551c47-7a38-40e0-af03-63c9e93a5942"), Name = "Lines" };

    private readonly SourceRoutingHandler _handler = new();
    private readonly ProviderPool _pool = new();
    private readonly LayerScopeWorkspace _layerScopes = new(SelectionProxy.Inert<IProjectSessionService>());

    public void Dispose()
    {
        _layerScopes.Dispose();
        _handler.Dispose();
    }

    private RestMapSelectionResolver Sut(int ceiling = OrderTargetSelectionOptions.DefaultMaxResolved)
    {
        var http = new HttpClient(_handler) { BaseAddress = new Uri("https://gw.test/api/workflow/") };
        return new RestMapSelectionResolver(new RestMapSelectionClient(http), _pool, _layerScopes, ceiling);
    }

    private ProviderEntry Add(string? tenantDomain, params AssetType[] assetTypes) =>
        _pool.Add(tenantDomain ?? "kernel", SelectionProxy.Remote(tenantDomain, assetTypes), "rest");

    private void ShowKernelAndSilos()
    {
        Add(null, Poles);
        Add(Cemar, Poles, Lines);
        Add(Coelba, Poles, Lines);
    }

    private static MapSelectionGesture Box() => new(MapSelectionTool.Box, [[[-44.5, -2.75], [-44.0, -2.25]]], false);

    private static string[]? PostedAssetTypeIds(string body)
    {
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("parameters").TryGetProperty("assetTypeIds", out var ids)
            ? ids.Deserialize<string[]>()
            : null;
    }

    // ── Fan-out routing ──────────────────────────────────────────────────────

    [Fact]
    public async Task KernelAndSilos_OneRequestPerSource_TheSiloHeaderOnEachSilo_NoneForTheKernel()
    {
        ShowKernelAndSilos();
        Add("COELBA.local", Lines);   // a second entry of a silo is the same source, whatever its case

        await Sut().ResolveAsync(Box(), CancellationToken.None);

        _handler.Requests.Select(r => r.Source).Should().BeEquivalentTo(["", Cemar, Coelba]);
        _handler.Requests.Select(r => r.Body).Distinct(StringComparer.Ordinal).Should().ContainSingle("every source gets the same normalised fence");
    }

    [Fact]
    public async Task Requests_RunConcurrently_EverySourceAskedBeforeAnyAnswers()
    {
        ShowKernelAndSilos();
        _handler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var resolving = Sut().ResolveAsync(Box(), CancellationToken.None);

        await _handler.Arrived(3).WaitAsync(TimeSpan.FromSeconds(10));
        resolving.IsCompleted.Should().BeFalse("no source has answered yet");
        _handler.Gate.SetResult();
        (await resolving).Should().BeEmpty();
    }

    [Fact]
    public async Task ClosedOrHiddenEntries_AndNonRemoteEntries_AreNoSource()
    {
        Add(null, Poles);
        Add(Cemar, Poles).IsEnabled = false;
        Add(Coelba, Poles).IsOpen = false;
        _pool.Add("local", SelectionProxy.Inert<IAssetProvider>());

        await Sut().ResolveAsync(Box(), CancellationToken.None);

        _handler.Requests.Select(r => r.Source).Should().Equal("");
    }

    [Fact]
    public async Task NoSourceShown_ResolvesToNoId_WithoutARequest()
    {
        Add(Cemar, Poles).IsEnabled = false;

        var ids = await Sut().ResolveAsync(Box(), CancellationToken.None);

        ids.Should().BeEmpty();
        _handler.Requests.Should().BeEmpty();
    }

    // ── Merge ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Ids_AreMerged_OrdinalDeDuplicated_AndOrdinalSorted_EachKeepingItsSource_TheFirstSourceWinningADuplicate()
    {
        ShowKernelAndSilos();
        _handler.Responses[""] = (HttpStatusCode.OK, Ids("b", "a"));
        _handler.Responses[Cemar] = (HttpStatusCode.OK, Ids("c", "a"));
        _handler.Responses[Coelba] = (HttpStatusCode.OK, Ids("A"));

        var entries = await Sut().ResolveAsync(Box(), CancellationToken.None);

        entries.Should().Equal(
            new MapSelectionEntry("A", Coelba),
            new MapSelectionEntry("a", null),
            new MapSelectionEntry("b", null),
            new MapSelectionEntry("c", Cemar));
    }

    // ── All or nothing ───────────────────────────────────────────────────────

    [Fact]
    public async Task OneSourceFails_TheGestureFails_AndTheOtherSourcesAreCancelled()
    {
        ShowKernelAndSilos();
        _handler.HoldUntil = 3;
        _handler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Responses[Coelba] = (HttpStatusCode.ServiceUnavailable, Problem("kernel.unavailable", 503));

        var act = () => Sut().ResolveAsync(Box(), CancellationToken.None);

        await act.Should().ThrowAsync<Exception>();
        _handler.Cancelled.Should().BeEquivalentTo(["", Cemar]);
    }

    [Fact]
    public async Task OneSourceFails_TheCoordinatorLeavesTheSelectionExactlyAsItWas()
    {
        ShowKernelAndSilos();
        _handler.Responses[Cemar] = (HttpStatusCode.OK, Ids("x1", "x2"));
        var selection = new MapSelectionSet();
        using var coordinator = new MapSelectionCoordinator(
            selection, Sut(), SelectionProxy.Inert<IMapSelectionInterop>(), NullLogger<MapSelectionCoordinator>.Instance, "map1");
        await coordinator.HandleGestureAsync(Box());
        selection.Ids.Should().BeEquivalentTo(["x1", "x2"]);

        _handler.HoldUntil = 6;
        _handler.Responses[Cemar] = (HttpStatusCode.OK, Ids("y1"));
        _handler.Responses[Coelba] = (HttpStatusCode.InternalServerError, "");
        await coordinator.HandleGestureAsync(Box());

        selection.Ids.Should().BeEquivalentTo(["x1", "x2"], "a failed source applies nothing, not even the other sources' ids");
        coordinator.Notice!.Kind.Should().Be(MapSelectionNoticeKind.Failed);
    }

    [Fact]
    public async Task OneSourceTooLarge_FailsTheGesture_AsThatSourcesSelectionTooLargeException()
    {
        ShowKernelAndSilos();
        _handler.Responses[Coelba] = (HttpStatusCode.UnprocessableEntity,
            Problem("selection.too-large", 422, "\"ceiling\":10000,\"matchedAtLeast\":10001"));

        var act = () => Sut().ResolveAsync(Box(), CancellationToken.None);

        (await act.Should().ThrowAsync<SelectionTooLargeException>()).Which.Should()
            .BeEquivalentTo(new { Ceiling = 10_000, MatchedAtLeast = 10_001 });
    }

    [Fact]
    public async Task CombinedResultOverTheCeiling_ThrowsSelectionTooLargeException()
    {
        ShowKernelAndSilos();
        _handler.Responses[""] = (HttpStatusCode.OK, Ids("a", "b"));
        _handler.Responses[Cemar] = (HttpStatusCode.OK, Ids("c", "d"));

        var act = () => Sut(ceiling: 3).ResolveAsync(Box(), CancellationToken.None);

        (await act.Should().ThrowAsync<SelectionTooLargeException>()).Which.Should()
            .BeEquivalentTo(new { Ceiling = 3, MatchedAtLeast = 4 });
    }

    [Fact]
    public async Task CombinedResultAtTheCeiling_AfterDeDuplication_IsResolved()
    {
        ShowKernelAndSilos();
        _handler.Responses[""] = (HttpStatusCode.OK, Ids("a", "b"));
        _handler.Responses[Cemar] = (HttpStatusCode.OK, Ids("b", "c"));

        var ids = await Sut(ceiling: 3).ResolveAsync(Box(), CancellationToken.None);

        ids.Select(e => e.FeatureId).Should().Equal("a", "b", "c");
    }

    // ── Cancellation ─────────────────────────────────────────────────────────

    [Fact]
    public async Task TheGesturesToken_IsForwardedToEverySource_AndCancelsThemAll()
    {
        ShowKernelAndSilos();
        _handler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();

        var resolving = Sut().ResolveAsync(Box(), cts.Token);
        await _handler.Arrived(3).WaitAsync(TimeSpan.FromSeconds(10));
        await cts.CancelAsync();
        var act = () => resolving;

        await act.Should().ThrowAsync<OperationCanceledException>();
        _handler.Tokens.Should().HaveCount(3).And.OnlyContain(t => t.IsCancellationRequested);
        _handler.Cancelled.Should().BeEquivalentTo(["", Cemar, Coelba]);
    }

    // ── Selectability ────────────────────────────────────────────────────────

    [Fact]
    public async Task ATypeUnselectableForASilo_IsLeftOutThere_ThroughAssetTypeIds_AndNowhereElse()
    {
        ShowKernelAndSilos();
        _layerScopes.Apply(new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { TenantDomain = Coelba, LayerId = Poles.Id, Selectable = false }],
        });

        await Sut().ResolveAsync(Box(), CancellationToken.None);

        var bySource = _handler.Requests.ToDictionary(r => r.Source, r => PostedAssetTypeIds(r.Body), StringComparer.Ordinal);
        bySource[Coelba].Should().Equal(Lines.Id.ToString());
        bySource[""].Should().BeNull("the override is coelba's");
        bySource[Cemar].Should().BeNull("the override is coelba's");
    }

    [Fact]
    public async Task ASourceWithNoSelectableTypeLeft_IsNotAsked()
    {
        ShowKernelAndSilos();
        _layerScopes.Apply(new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride { TenantDomain = Cemar, LayerId = Poles.Id, Selectable = false },
                new ProjectLayerOverride { TenantDomain = Cemar, LayerId = Lines.Id, Visible = false },
            ],
        });

        await Sut().ResolveAsync(Box(), CancellationToken.None);

        _handler.Requests.Select(r => r.Source).Should().BeEquivalentTo(["", Coelba]);
    }

    [Fact]
    public async Task ThePreviewScope_IsTheOneApplied_AsTheMapDrawsIt()
    {
        Add(null, Poles, Lines);
        _layerScopes.SetPreview(new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = Lines.Id, Selectable = false }],
        });

        await Sut().ResolveAsync(Box(), CancellationToken.None);

        PostedAssetTypeIds(_handler.Requests.Single().Body).Should().Equal(Poles.Id.ToString());
    }

    // ── The client's tenant domain ───────────────────────────────────────────

    [Fact]
    public async Task Client_InvalidTenantDomain_IsRefused_WithoutARequest()
    {
        var http = new HttpClient(_handler) { BaseAddress = new Uri("https://gw.test/api/workflow/") };
        var client = new RestMapSelectionClient(http);

        var act = () => client.ResolveAsync("polygon-fence", new Dictionary<string, object>(StringComparer.Ordinal), "not a host/", CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        _handler.Requests.Should().BeEmpty();
    }
}
