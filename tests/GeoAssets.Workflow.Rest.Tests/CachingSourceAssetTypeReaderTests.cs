using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Workflow.Targets;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Workflow.Rest.Tests;

/// <summary>
/// <see cref="CachingSourceAssetTypeReader"/> over <see cref="SourceAssetTypeCache"/> (XD01-566): one read per source while it is
/// fresh, by the injected clock; the kernel and each silo apart, silos by tenant domain ignoring case; at most
/// <see cref="SourceAssetTypeCacheOptions.MaxSources"/> sources; failures and cancellations never cached.
/// </summary>
public sealed class CachingSourceAssetTypeReaderTests
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
    private readonly CountingReader _inner = new();

    private CachingSourceAssetTypeReader Sut(int maxSources = 64) =>
        new(_inner, new SourceAssetTypeCache(_clock, new SourceAssetTypeCacheOptions { TimeToLive = Ttl, MaxSources = maxSources }));

    [Fact]
    public async Task ASource_IsReadOnce_WhileFresh_AndAgainOnceItsTimeToLiveHasPassed()
    {
        var sut = Sut();

        var first = await sut.GetAssetTypesAsync("cemar.local", CancellationToken.None);
        _clock.Advance(Ttl - TimeSpan.FromSeconds(1));
        var second = await sut.GetAssetTypesAsync("CEMAR.local", CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(1));
        var third = await sut.GetAssetTypesAsync("cemar.local", CancellationToken.None);

        _inner.Reads.Should().Equal("cemar.local", "cemar.local");
        second.Should().BeEquivalentTo(first);
        third.Single().Name.Should().Be("read 2 of cemar.local");
    }

    [Fact]
    public async Task TheKernel_AndEachSilo_AreCachedApart()
    {
        var sut = Sut();

        var kernel = await sut.GetAssetTypesAsync(null, CancellationToken.None);
        var cemar = await sut.GetAssetTypesAsync("cemar.local", CancellationToken.None);
        var coelba = await sut.GetAssetTypesAsync("coelba.local", CancellationToken.None);
        await sut.GetAssetTypesAsync(null, CancellationToken.None);
        await sut.GetAssetTypesAsync("coelba.local", CancellationToken.None);

        _inner.Reads.Should().Equal("(kernel)", "cemar.local", "coelba.local");
        kernel.Single().Name.Should().Be("read 1 of (kernel)");
        cemar.Single().Name.Should().Be("read 1 of cemar.local");
        coelba.Single().Name.Should().Be("read 1 of coelba.local");
    }

    [Fact]
    public async Task AFailedRead_IsNotCached_AndTheNextCallReadsAgain()
    {
        var sut = Sut();
        _inner.FailNext = true;

        var failing = () => sut.GetAssetTypesAsync(null, CancellationToken.None);
        await failing.Should().ThrowAsync<SourceAssetTypesUnavailableException>();
        var types = await sut.GetAssetTypesAsync(null, CancellationToken.None);

        _inner.Reads.Should().Equal("(kernel)", "(kernel)");
        types.Single().Name.Should().Be("read 2 of (kernel)");
    }

    [Fact]
    public async Task ACancelledCall_ReadsNothing_EvenWhenTheSourceIsCached()
    {
        var sut = Sut();
        await sut.GetAssetTypesAsync(null, CancellationToken.None);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var cached = () => sut.GetAssetTypesAsync(null, cts.Token);
        var uncached = () => sut.GetAssetTypesAsync("cemar.local", cts.Token);

        await cached.Should().ThrowAsync<OperationCanceledException>();
        await uncached.Should().ThrowAsync<OperationCanceledException>();
        _inner.Reads.Should().Equal("(kernel)");
    }

    [Fact]
    public async Task TheCache_HoldsAtMostMaxSources_DroppingTheOneClosestToExpiry()
    {
        var cache = new SourceAssetTypeCache(_clock, new SourceAssetTypeCacheOptions { TimeToLive = Ttl, MaxSources = 2 });
        var sut = new CachingSourceAssetTypeReader(_inner, cache);

        await sut.GetAssetTypesAsync("a.local", CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await sut.GetAssetTypesAsync("b.local", CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await sut.GetAssetTypesAsync("c.local", CancellationToken.None);
        await sut.GetAssetTypesAsync("b.local", CancellationToken.None);
        await sut.GetAssetTypesAsync("a.local", CancellationToken.None);

        cache.Count.Should().Be(2);
        _inner.Reads.Should().Equal("a.local", "b.local", "c.local", "a.local");
    }

    [Fact]
    public async Task MakingRoom_DropsTheExpiredSourcesFirst()
    {
        var cache = new SourceAssetTypeCache(_clock, new SourceAssetTypeCacheOptions { TimeToLive = Ttl, MaxSources = 2 });
        var sut = new CachingSourceAssetTypeReader(_inner, cache);
        await sut.GetAssetTypesAsync("a.local", CancellationToken.None);
        await sut.GetAssetTypesAsync("b.local", CancellationToken.None);
        _clock.Advance(Ttl);

        await sut.GetAssetTypesAsync("c.local", CancellationToken.None);

        cache.Count.Should().Be(1);
    }

    [Fact]
    public void RewritingAHeldSource_TakesNoRoom()
    {
        var cache = new SourceAssetTypeCache(_clock, new SourceAssetTypeCacheOptions { TimeToLive = Ttl, MaxSources = 1 });

        cache.Set("a.local", []);
        cache.Set("A.LOCAL", [new AssetType { Name = "again" }]);

        cache.Count.Should().Be(1);
        cache.TryGet("a.local", out var types).Should().BeTrue();
        types.Single().Name.Should().Be("again");
    }

    [Fact]
    public void TheCache_KeepsACopy_OfWhatItWasGiven()
    {
        var cache = new SourceAssetTypeCache(_clock, new SourceAssetTypeCacheOptions());
        var given = new List<AssetType> { new() { Name = "one" } };

        cache.Set(null, given);
        given.Add(new AssetType { Name = "two" });

        cache.TryGet(null, out var types).Should().BeTrue();
        types.Should().ContainSingle();
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(60, 0)]
    public void InvalidOptions_AreRefused(int ttlSeconds, int maxSources)
    {
        var options = new SourceAssetTypeCacheOptions { TimeToLive = TimeSpan.FromSeconds(ttlSeconds), MaxSources = maxSources };

        options.IsValid.Should().BeFalse();
        var act = () => new SourceAssetTypeCache(_clock, options);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TheDefaults_AreFiveMinutes_And64Sources()
    {
        var options = new SourceAssetTypeCacheOptions();

        options.TimeToLive.Should().Be(TimeSpan.FromMinutes(5));
        options.MaxSources.Should().Be(64);
        options.IsValid.Should().BeTrue();
        SourceAssetTypeCacheOptions.SectionName.Should().Be("GeoCoreServer:AssetTypeCache");
    }

    [Fact]
    public void NullArguments_AreRefused()
    {
        var cache = new SourceAssetTypeCache(_clock, new SourceAssetTypeCacheOptions());

        ((Action)(() => _ = new CachingSourceAssetTypeReader(null!, cache))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new CachingSourceAssetTypeReader(_inner, null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new SourceAssetTypeCache(null!, new SourceAssetTypeCacheOptions()))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new SourceAssetTypeCache(_clock, null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => cache.Set(null, null!))).Should().Throw<ArgumentNullException>();
    }

    /// <summary>Answers one asset type per read, named after the read's count and source; can fail its next read.</summary>
    private sealed class CountingReader : ISourceAssetTypeReader
    {
        public List<string> Reads { get; } = [];

        public bool FailNext { get; set; }

        public Task<IReadOnlyList<AssetType>> GetAssetTypesAsync(string? sourceTenantDomain, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var source = sourceTenantDomain ?? "(kernel)";
            Reads.Add(source);
            if (FailNext)
            {
                FailNext = false;
                throw new SourceAssetTypesUnavailableException("down");
            }

            var count = Reads.Count(r => string.Equals(r, source, StringComparison.Ordinal));
            return Task.FromResult<IReadOnlyList<AssetType>>([new AssetType { Name = $"read {count} of {source}" }]);
        }
    }
}
