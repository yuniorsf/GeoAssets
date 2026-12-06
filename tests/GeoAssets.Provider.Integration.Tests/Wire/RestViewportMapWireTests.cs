using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services.Rendering;
using Microsoft.Extensions.Logging;
using Xunit;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>
/// XD01-587 — the map's viewport pass (<see cref="MapViewportRenderer"/> with the <see cref="VectorFeatureMapLayerRenderer"/>)
/// over two REST entries on the wire, one of whose servers answers a <c>features/bounds</c> page cut off mid-document yet
/// still ending in <c>]</c>: that entry's read is refused as the translated invalid response, logged and skipped, its page
/// never reaching the map's script; the other entry is drawn, and the pass removes nothing.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Providers")]
public sealed class RestViewportMapWireTests : IAsyncDisposable
{
    private const string Div = "geoassets-map";

    private readonly RestWireServer _broken = new();
    private readonly RestWireServer _healthy = new();
    private readonly ProviderHost _host = new();

    public async ValueTask DisposeAsync()
    {
        _host.Dispose();
        await _broken.DisposeAsync();
        await _healthy.DisposeAsync();
    }

    [Fact]
    public async Task AnEntryWhosePageIsCutOffButEndsInABracket_IsSkipped_AndTheOtherEntryIsDrawn()
    {
        var whole = JsonSerializer.Serialize(new[] { RestWireServer.Pole("p1", "Pole 1"), RestWireServer.Pole("p2", "Pole 2") }, GeoJsonSerializer.Options);
        var cut = whole[..(whole.IndexOf(']', StringComparison.Ordinal) + 1)];
        _broken.On(RestWireServer.Get("/features/bounds"), WireStubs.RawJson(cut));
        using var broken = await _host.ConnectRestAsync(_broken.ApiBase);
        using var healthy = await _host.ConnectRestAsync(_healthy.ApiBase);
        var map = RecordingMap.Create();
        var log = new WarningLog();
        using var renderer = new MapViewportRenderer(
            map,
            new ProviderMapLayerRendererChain([new VectorFeatureMapLayerRenderer(map, new FeatureRenderPipeline())]),
            TimeProvider.System,
            log);

        var outcome = await renderer.RenderNowAsync(Div, new ViewportQuery(new BoundingBox(-39, -13, -38, -12), 14),
            () => [Request("Broken", broken), Request("Healthy", healthy)]);

        outcome.Should().NotBeNull();
        outcome!.Value.Count.Should().Be(1, "the healthy entry's one page is drawn");
        var recorder = (RecordingMap)map;
        recorder.RawJsonBatches.Should().ContainSingle().Which.Should().Contain("\"p1\"").And.NotBe(cut);
        recorder.Calls.Should().Equal(["begin", "raw"], "a pass an entry failed in removes nothing");
        var warning = log.Warnings.Should().ContainSingle().Which;
        warning.Message.Should().Contain("'Broken'");
        warning.Exception.Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().StartWith("Could not load the features in view from the GeoAssets server at " + _broken.ApiBase)
            .And.Contain(": invalid response");
        warning.Exception!.InnerException.Should().BeOfType<InvalidDataException>();
    }

    private static MapLayerRenderRequest Request(string name, IAssetProvider provider) =>
        MapLayerRenderRequest.For(Div, new ProviderEntry { Name = name, Provider = provider });

    /// <summary>An <see cref="IMapInterop"/> recording the viewport pass and its raw pages; any other call fails the
    /// test.</summary>
    internal class RecordingMap : DispatchProxy
    {
        public ConcurrentQueue<string> RawJsonBatches { get; } = new();

        public ConcurrentQueue<string> Calls { get; } = new();

        public static IMapInterop Create() => Create<IMapInterop, RecordingMap>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IMapInterop.BeginViewportRenderAsync):
                    Calls.Enqueue("begin");
                    return Task.FromResult(1);
                case nameof(IMapInterop.EndViewportRenderAsync):
                    Calls.Enqueue("end");
                    return Task.CompletedTask;
                case nameof(IMapInterop.RenderFeatureBatchRawJsonAsync):
                    Calls.Enqueue("raw");
                    RawJsonBatches.Enqueue((string)args![1]!);
                    return Task.CompletedTask;
                default:
                    throw new NotSupportedException($"The viewport pass called {targetMethod?.Name}.");
            }
        }
    }

    // DispatchProxy needs an unsealed base; this is the only subtype of RecordingMap in the assembly.
    private sealed class RecordingMapDerived : RecordingMap;

    private sealed class WarningLog : ILogger
    {
        public ConcurrentQueue<(string Message, Exception? Exception)> Warnings { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Enqueue((formatter(state, exception), exception));
        }
    }
}
