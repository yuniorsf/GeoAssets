using System.Diagnostics;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;
using GeoAssets.Provider.PMTiles;
using GeoAssets.Provider.PMTiles.Packs;
using GeoAssets.Provider.PMTiles.Remote;
using GeoAssets.Provider.PMTiles.Tests;
using GeoAssets.Testing.ProviderFixtures;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>
/// XD01-549 — a remote <c>.pmtiles</c> archive read over HTTP Range requests: the versioned fixture
/// (<c>tests/fixtures/providers/poles.pmtiles</c>) served by <see cref="PMTilesRangeResponder"/> reads the same tiles, and
/// through the <c>pmtiles</c> plugin the same features, as the local file; each fault the server can inject fails with its
/// <see cref="PMTilesRemoteFailure"/> (the plugin's <see cref="InvalidOperationException"/> wrapping it); the caller's
/// cancellation stays one; directories and — through the host's tile cache — tiles are not requested twice. The client
/// timeout is <see cref="WireStubs.ClientTimeout"/>, the request timeout <see cref="WireStubs.SlowCaseClientTimeout"/>
/// only in the slow case (XD01-563).
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Providers")]
public sealed class PMTilesRangeWireTests : IDisposable
{
    private static readonly BoundingBox PolesView = new(-38.52, -13.01, -38.43, -12.96);

    private readonly string _fixture = ProviderFixtureDataset.Verified(ProviderFixtureDataset.PMTiles);
    private readonly PMTilesRangeResponder _responder;
    private readonly HttpClient _http = new() { Timeout = WireStubs.ClientTimeout };
    private readonly string _storage = Path.Combine(Path.GetTempPath(), "xd01-549-" + Guid.NewGuid().ToString("N"));

    public PMTilesRangeWireTests() => _responder = new PMTilesRangeResponder(File.ReadAllBytes(_fixture));

    public void Dispose()
    {
        _responder.Dispose();
        _http.Dispose();
        if (Directory.Exists(_storage))
            Directory.Delete(_storage, recursive: true);
    }

    private Task<PMTilesArchive> OpenRemoteAsync(TimeSpan? requestTimeout = null, CancellationToken ct = default) =>
        PMTilesArchive.OpenRemoteAsync(_responder.Url, _http, requestTimeout ?? WireStubs.ClientTimeout, ct);

    private ServiceProvider Host(ITileCache? cache = null, bool withStorage = false)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new PMTilesRemoteOptions { HttpClient = _http, RequestTimeout = WireStubs.ClientTimeout });
        if (cache is not null) services.AddSingleton(cache);
        if (withStorage) services.AddPMTilesPackStorage(_storage);
        return services.BuildServiceProvider();
    }

    private static ProviderConfig PackConfig(string pathOrUrl) => new(new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["name"] = "Poles",
        [PMTilesPackProviderPlugin.PackPathKey] = pathOrUrl,
    });

    private static IEnumerable<TileAddress> TilesOfThePoles() =>
        Enumerable.Range(ProviderFixtureDataset.PMTilesMinZoom, ProviderFixtureDataset.PMTilesMaxZoom - ProviderFixtureDataset.PMTilesMinZoom + 1)
            .SelectMany(zoom => ProviderFixtureDataset.Poles.Select(p => TileAddress.Containing(p.Lon, p.Lat, zoom)))
            .Distinct();

    private static string Json(IReadOnlyList<GeoFeature> features) => JsonSerializer.Serialize(features, GeoJsonSerializer.Options);

    // ── Healthy wire ──────────────────────────────────────────────────────────

    [Fact]
    public async Task ARemoteArchive_ReadsTheSameTiles_AsTheLocalFile()
    {
        using var local = await PMTilesArchive.OpenAsync(_fixture, CancellationToken.None);
        using var remote = await OpenRemoteAsync();

        remote.IsRemote.Should().BeTrue();
        local.IsRemote.Should().BeFalse();
        remote.Path.Should().Be(_responder.Url.OriginalString);
        remote.Header.Should().Be(local.Header);
        remote.VectorLayerIds.Should().Equal(local.VectorLayerIds);
        _responder.Requests.Should().ContainSingle("the head read holds the header, root directory and metadata of a small archive")
            .Which.Range.Should().Be("bytes=0-16383");

        var tiles = TilesOfThePoles().ToList();
        foreach (var tile in tiles)
        {
            var stored = await remote.GetTileAsync(tile, CancellationToken.None);
            stored.Should().NotBeNull("the archive has tile {0}", tile);
            stored.Should().Equal(await local.GetTileAsync(tile, CancellationToken.None), "tile {0}", tile);
        }

        (await remote.GetTileAsync(new TileAddress(10, 0, 0), CancellationToken.None)).Should().BeNull("a tile the directory lacks is never requested");
        _responder.Requests.Should().HaveCount(1 + tiles.Count, "one Range request per tile; the root directory is never read again");
        _responder.Requests.Skip(1).Should().OnlyContain(r => r.Range != null && r.Range.StartsWith("bytes=", StringComparison.Ordinal));
        _responder.Requests.Should().OnlyContain(r => r.AcceptEncoding == "identity" && r.Authorization == null);
    }

    [Fact]
    public async Task ThePmtilesPlugin_ReadsARemotePack_AsItReadsTheLocalFile_WithoutImportingIt()
    {
        using var host = Host(withStorage: true);
        var plugin = new PMTilesPackProviderPlugin();
        var remoteConfig = PackConfig(_responder.Url.OriginalString);

        using var remote = (PMTilesPackAssetProvider)await plugin.CreateAsync(remoteConfig, host);
        using var localHost = Host();
        using var local = (PMTilesPackAssetProvider)await plugin.CreateAsync(PackConfig(_fixture), localHost);

        remote.Pack.Id.Should().Be(local.Pack.Id, "a remote pack has the id its downloaded copy has");
        remote.Pack.Archive.IsRemote.Should().BeTrue();
        remoteConfig.Get(PMTilesPackProviderPlugin.PackPathKey).Should().Be(_responder.Url.OriginalString, "a remote pack is reconnected from its URL");
        Directory.Exists(_storage).Should().BeFalse("a remote pack is read where it is, never imported into the storage");
        remote.GetAll().Should().HaveCount(ProviderFixtureDataset.Poles.Count);
        Json(remote.GetAll()).Should().Be(Json(local.GetAll()), "the overview decodes the same features");

        for (var mapZoom = 4; mapZoom <= 12; mapZoom += 4)
        {
            var remoteFeatures = await remote.ReadAsync(PolesView, mapZoom);
            remoteFeatures.Should().HaveCount(ProviderFixtureDataset.Poles.Count, "map zoom {0}", mapZoom);
            Json(remoteFeatures).Should().Be(Json(await local.ReadAsync(PolesView, mapZoom)), "map zoom {0}", mapZoom);
        }
    }

    // ── Faults ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(nameof(RangeFault.IgnoreRange), PMTilesRemoteFailure.RangeIgnored, "*ignored the Range request*(200)*")]
    [InlineData(nameof(RangeFault.NotSatisfiable), PMTilesRemoteFailure.RangeNotSatisfiable, "*(416, Content-Range 'bytes */3510')*")]
    [InlineData(nameof(RangeFault.Truncated), PMTilesRemoteFailure.Truncated, "*1755 of the 3510 bytes*truncated*")]
    [InlineData(nameof(RangeFault.WrongContentRange), PMTilesRemoteFailure.InvalidContentRange, "*Content-Range 'bytes 1-3510/3511' is not the requested bytes 0-16383*")]
    public async Task AFaultyAnswer_ToTheHeadRead_FailsTheOpen_WithItsReason(string fault, PMTilesRemoteFailure reason, string message)
    {
        _responder.Fault = Enum.Parse<RangeFault>(fault);

        var act = () => OpenRemoteAsync();

        (await act.Should().ThrowAsync<PMTilesRemoteException>())
            .Where(e => e.Reason == reason)
            .WithMessage(message)
            .WithMessage($"*'{_responder.Url}'*");
    }

    [Theory]
    [InlineData(nameof(RangeFault.IgnoreRange), PMTilesRemoteFailure.RangeIgnored)]
    [InlineData(nameof(RangeFault.NotSatisfiable), PMTilesRemoteFailure.RangeNotSatisfiable)]
    [InlineData(nameof(RangeFault.Truncated), PMTilesRemoteFailure.Truncated)]
    [InlineData(nameof(RangeFault.WrongContentRange), PMTilesRemoteFailure.InvalidContentRange)]
    public async Task AFaultyAnswer_ToATileRead_FailsThatRead_WithItsReason(string fault, PMTilesRemoteFailure reason)
    {
        using var remote = await OpenRemoteAsync();
        _responder.Fault = Enum.Parse<RangeFault>(fault);
        var pole = ProviderFixtureDataset.Poles[0];

        var act = () => remote.GetTileAsync(TileAddress.Containing(pole.Lon, pole.Lat, 10), CancellationToken.None);

        (await act.Should().ThrowAsync<PMTilesRemoteException>()).Where(e => e.Reason == reason);
    }

    [Fact]
    public async Task ThePlugin_RefusesARemotePack_AServerAnswersWithoutRanges()
    {
        _responder.Fault = RangeFault.IgnoreRange;
        using var host = Host();

        var act = () => new PMTilesPackProviderPlugin().CreateAsync(PackConfig(_responder.Url.OriginalString), host);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage($"The remote map pack '{_responder.Url}' can't be used: *ignored the Range request*")
            .WithInnerException<PMTilesRemoteException>().Where(e => e.Reason == PMTilesRemoteFailure.RangeIgnored && e.StatusCode == HttpStatusCode.OK);
    }

    [Fact]
    public async Task ThePlugin_RefusesAPlainHttpUrl_OffLoopback_BeforeAnyRequest()
    {
        using var host = Host();

        var act = () => new PMTilesPackProviderPlugin().CreateAsync(PackConfig("http://tiles.example/poles.pmtiles"), host);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*https://*");
        _responder.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnArchiveReplacedMidRead_FailsTheNextRead(bool newETag)
    {
        using var remote = await OpenRemoteAsync();
        var pole = ProviderFixtureDataset.Poles[0];
        (await remote.GetTileAsync(TileAddress.Containing(pole.Lon, pole.Lat, 10), CancellationToken.None)).Should().NotBeNull();

        if (newETag)
            _responder.ETag = "\"poles-v2\"";
        else
            _responder.LastModified = _responder.LastModified.AddMinutes(5);
        var act = () => remote.GetTileAsync(TileAddress.Containing(pole.Lon, pole.Lat, 9), CancellationToken.None);

        (await act.Should().ThrowAsync<PMTilesRemoteException>())
            .Where(e => e.Reason == PMTilesRemoteFailure.ArchiveChanged)
            .WithMessage(newETag ? "*was replaced while it was read (its ETag changed)*" : "*(its Last-Modified changed)*");
    }

    [Fact]
    public async Task ASlowAnswer_PastTheRequestTimeout_IsATimeout()
    {
        _responder.Fault = RangeFault.Slow;
        var watch = Stopwatch.StartNew();

        var act = () => OpenRemoteAsync(WireStubs.SlowCaseClientTimeout);

        (await act.Should().ThrowAsync<PMTilesRemoteException>())
            .Where(e => e.Reason == PMTilesRemoteFailure.Timeout)
            .WithMessage("*didn't answer within 5 s*");
        watch.Elapsed.Should().BeLessThan(WireStubs.SlowDelay, "the request timeout ends the read, not the server");
    }

    [Fact]
    public async Task TheCallersCancellation_StaysACancellation()
    {
        _responder.Fault = RangeFault.Slow;
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var watch = Stopwatch.StartNew();

        var act = () => OpenRemoteAsync(ct: cancel.Token);

        await act.Should().ThrowAsync<OperationCanceledException>("a caller's cancellation is not a remote failure");
        watch.Elapsed.Should().BeLessThan(WireStubs.SlowCaseClientTimeout, "the caller's cancellation ends the read at once");
        (await WireStubs.CountSentAsync(() => _responder.Requests.Count)).Should().Be(1);
    }

    // ── Caching ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARemotePacksTiles_AreReadOnce_ThroughTheHostsTileCache()
    {
        var cache = new RecordingTileCache();
        using var host = Host(cache);
        using var remote = (PMTilesPackAssetProvider)await new PMTilesPackProviderPlugin().CreateAsync(PackConfig(_responder.Url.OriginalString), host);
        await remote.ReadAsync(PolesView, 12);
        var afterFirstRead = _responder.Requests.Count;
        afterFirstRead.Should().BeGreaterThan(1, "the open and the tiles under the view were requested");

        var again = await remote.ReadAsync(PolesView, 12);

        again.Should().HaveCount(ProviderFixtureDataset.Poles.Count);
        _responder.Requests.Should().HaveCount(afterFirstRead, "every tile of the second read comes from the tile cache");
        cache.Sets.Should().NotBeEmpty().And.OnlyContain(key => key.Contains(remote.Pack.Id, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutATileCache_OnlyTheTileIsRequestedAgain_NeverTheDirectories()
    {
        using var remote = await OpenRemoteAsync();
        var pole = ProviderFixtureDataset.Poles[0];
        var tile = TileAddress.Containing(pole.Lon, pole.Lat, 10);

        await remote.GetTileAsync(tile, CancellationToken.None);
        await remote.GetTileAsync(tile, CancellationToken.None);

        _responder.Requests.Should().HaveCount(3, "the head once, then the tile's own bytes each time");
        _responder.Requests.Skip(1).Select(r => r.Range).Distinct(StringComparer.Ordinal).Should().ContainSingle();
    }
}
