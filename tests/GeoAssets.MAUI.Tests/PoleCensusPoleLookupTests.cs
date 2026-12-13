using System.Net;
using FluentAssertions;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.MAUI.Services.FieldWork;
using GeoAssets.Shared.Tests;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>XD01-668: a census's pole comes from the kernel, else — offline — from the map's copy, and every lookup ends.</summary>
public sealed class PoleCensusPoleLookupTests
{
    private const string PoleId = "pole-7";

    private static readonly GeoFeature KernelPole = new() { Id = PoleId, Properties = new() { Name = "kernel" } };
    private static readonly GeoFeature MapPole = new() { Id = PoleId, Properties = new() { Name = "map" } };

    private static TestAssetProvider MapHolding(params GeoFeature[] features)
    {
        var assets = new TestAssetProvider();
        foreach (var feature in features)
            assets.Add(feature);
        return assets;
    }

    [Fact]
    public async Task TheKernelAnswers_ItsPoleIsUsed()
    {
        var lookup = new PoleCensusPoleLookup(new FakeKernel(_ => Task.FromResult<GeoFeature?>(KernelPole)), MapHolding(MapPole));

        var result = await lookup.LookupAsync(PoleId);

        result.Should().Be(new PoleCensusPoleLookupResult(KernelPole, PoleCensusPoleLookupOutcome.Found));
    }

    [Fact]
    public async Task TheKernelHasNoSuchPole_NotFound_WithNoLocalFallback()
    {
        var lookup = new PoleCensusPoleLookup(new FakeKernel(_ => Task.FromResult<GeoFeature?>(null)), MapHolding(MapPole));

        var result = await lookup.LookupAsync(PoleId);

        result.Should().Be(new PoleCensusPoleLookupResult(null, PoleCensusPoleLookupOutcome.NotFound));
    }

    public static TheoryData<Exception> Unreachable() => new()
    {
        new HttpRequestException("Connection refused", new System.Net.Sockets.SocketException(111)),
        new HttpRequestException("Bad gateway", null, HttpStatusCode.BadGateway),
        new TaskCanceledException("Timed out", new TimeoutException()),
        new InvalidOperationException("token acquisition", new HttpRequestException("No route to host")),
    };

    [Theory]
    [MemberData(nameof(Unreachable))]
    public async Task TheKernelCantBeReached_TheMapsCopyIsUsed(Exception failure)
    {
        var lookup = new PoleCensusPoleLookup(new FakeKernel(_ => Task.FromException<GeoFeature?>(failure)), MapHolding(MapPole));

        var result = await lookup.LookupAsync(PoleId);

        result.Should().Be(new PoleCensusPoleLookupResult(MapPole, PoleCensusPoleLookupOutcome.FoundLocally));
    }

    [Fact]
    public async Task TheKernelCantBeReached_AndTheMapDoesntHoldThePole_Unavailable()
    {
        var lookup = new PoleCensusPoleLookup(
            new FakeKernel(_ => Task.FromException<GeoFeature?>(new HttpRequestException("Connection refused"))), MapHolding());

        var result = await lookup.LookupAsync(PoleId);

        result.Should().Be(new PoleCensusPoleLookupResult(null, PoleCensusPoleLookupOutcome.Unavailable));
    }

    public static TheoryData<Exception> Refused() => new()
    {
        new HttpRequestException("Unauthorized", null, HttpStatusCode.Unauthorized),
        new UnauthorizedAccessException("Not authorized."),
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task TheKernelRefuses_Failed_WithNoLocalFallback(Exception failure)
    {
        var lookup = new PoleCensusPoleLookup(new FakeKernel(_ => Task.FromException<GeoFeature?>(failure)), MapHolding(MapPole));

        var result = await lookup.LookupAsync(PoleId);

        result.Should().Be(new PoleCensusPoleLookupResult(null, PoleCensusPoleLookupOutcome.Failed));
    }

    [Fact]
    public async Task TheCallersCancellation_IsNotSwallowed()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var lookup = new PoleCensusPoleLookup(
            new FakeKernel(ct => Task.FromCanceled<GeoFeature?>(ct)), MapHolding(MapPole));

        var act = () => lookup.LookupAsync(PoleId, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public Task AnUnexpectedFailure_IsNotSwallowed()
    {
        var lookup = new PoleCensusPoleLookup(
            new FakeKernel(_ => Task.FromException<GeoFeature?>(new FormatException("bad body"))), MapHolding(MapPole));

        var act = () => lookup.LookupAsync(PoleId);

        return act.Should().ThrowAsync<FormatException>();
    }

    private sealed class FakeKernel(Func<CancellationToken, Task<GeoFeature?>> getFeature) : IGeoCoreClient
    {
        public Task<GeoFeature?> GetFeatureByIdAsync(string id, CancellationToken ct = default) => getFeature(ct);

        public Task<AssetBatchAppliedEvent> ExecuteAssetDeltaBatchAsync(
            AssetMutationBatchRequestedEvent batch, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<PagedResult<GeoFeature>> QueryFeaturesAsync(AssetQuery query, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> GetNeighborIdsAsync(
            string featureId, string? edgeKind = null, string? targetAssetTypeId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetNeighborIdsBatchAsync(
            IReadOnlyList<string> featureIds, string? edgeKind = null, string? targetAssetTypeId = null,
            CancellationToken ct = default) => throw new NotSupportedException();
    }
}
