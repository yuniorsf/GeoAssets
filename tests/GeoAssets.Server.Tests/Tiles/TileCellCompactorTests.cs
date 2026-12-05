using System.Collections.Concurrent;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Server.Modules.PostgresSpatial;
using GeoAssets.Server.Tests.FeatureCaches;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Server.Tests.Tiles;

/// <summary>
/// XD01-606 — <see cref="TileCellCompactor"/> over a scripted <see cref="ITileCellCompaction"/> and a
/// <see cref="RecordingTimeProvider"/>: a full batch is followed by the next at once, a partial one (or none) waits
/// <see cref="TileCellCompactor.Interval"/>, a failure is retried after it, and stopping the host ends the loop; and the
/// <c>postgres-spatial</c> module registers both.
/// </summary>
public sealed class TileCellCompactorTests
{
    [Fact]
    public async Task FullBatches_FollowOneAnotherAtOnce_AndAPartialOneWaitsTheInterval()
    {
        var compaction = new ScriptedCompaction(batchSize: 3, 3, 3, 1);
        var time = new RecordingTimeProvider();
        using var compactor = new TileCellCompactor(compaction, time, NullLogger<TileCellCompactor>.Instance);

        await compactor.StartAsync(CancellationToken.None);
        await time.WaitForDelaysAsync(1);

        compaction.Calls.Should().Be(3, "two full batches, then the partial one");
        time.Delays.Should().Equal(TileCellCompactor.Interval);

        time.Advance(TileCellCompactor.Interval);
        await time.WaitForDelaysAsync(2);
        compaction.Calls.Should().Be(4, "nothing pending: one compaction per interval");
        await compactor.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AFailedCompaction_IsTriedAgainAfterTheInterval()
    {
        var compaction = new ScriptedCompaction(batchSize: 3);
        compaction.FailNext(new InvalidOperationException("The database is down."));
        var time = new RecordingTimeProvider();
        using var compactor = new TileCellCompactor(compaction, time, NullLogger<TileCellCompactor>.Instance);

        await compactor.StartAsync(CancellationToken.None);
        await time.WaitForDelaysAsync(1);
        compaction.Calls.Should().Be(1);

        time.Advance(TileCellCompactor.Interval);
        await time.WaitForDelaysAsync(2);
        compaction.Calls.Should().Be(2);
        await compactor.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task StoppingTheHost_EndsTheLoop_WhileItWaits()
    {
        var compaction = new ScriptedCompaction(batchSize: 3);
        var time = new RecordingTimeProvider();
        using var compactor = new TileCellCompactor(compaction, time, NullLogger<TileCellCompactor>.Instance);

        await compactor.StartAsync(CancellationToken.None);
        await time.WaitForDelaysAsync(1);
        await compactor.StopAsync(CancellationToken.None);

        compactor.ExecuteTask.Should().NotBeNull();
        compactor.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
        compaction.Calls.Should().Be(1);
    }

    [Fact]
    public async Task StoppingTheHost_EndsTheLoop_WhileItCompacts()
    {
        var compaction = new ScriptedCompaction(batchSize: 3) { WaitForCancellation = true };
        using var compactor = new TileCellCompactor(compaction, new RecordingTimeProvider(), NullLogger<TileCellCompactor>.Instance);

        await compactor.StartAsync(CancellationToken.None);
        await compaction.WaitForCallsAsync(1);
        await compactor.StopAsync(CancellationToken.None);

        compactor.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public void TheCompactor_RequiresItsCollaborators()
    {
        var compaction = new ScriptedCompaction(batchSize: 1);
        var logger = NullLogger<TileCellCompactor>.Instance;

        FluentActions.Invoking(() => new TileCellCompactor(null!, TimeProvider.System, logger)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new TileCellCompactor(compaction, null!, logger)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new TileCellCompactor(compaction, TimeProvider.System, null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void ThePostgresSpatialModule_RegistersTheCompaction_AndItsCompactor()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal) { ["ConnectionStrings:GeoAssets"] = "Host=localhost;Database=x" })
            .Build();
        services.AddSingleton<IAssetProvider>(new TestAssetProvider());

        new PostgresSpatialModule().ConfigureServices(services, configuration);

        services.Should().ContainSingle(d => d.ServiceType == typeof(ITileCellCompaction))
            .Which.Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Should().ContainSingle(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(TileCellCompactor));
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<ITileCellCompaction>().Should().BeOfType<PostgresTileCellCompaction>()
            .Which.BatchSize.Should().Be(PostgresTileCellCompaction.DefaultBatchSize);
    }

    /// <summary>Answers its scripted counts in order, then 0; fails once when told; counts its calls.</summary>
    private sealed class ScriptedCompaction(int batchSize, params int[] counts) : ITileCellCompaction
    {
        private readonly ConcurrentQueue<int> _counts = new(counts);
        private Exception? _failure;
        private int _calls;

        public int BatchSize => batchSize;

        public int Calls => Volatile.Read(ref _calls);

        /// <summary>Whether a compaction waits until it is cancelled.</summary>
        public bool WaitForCancellation { get; init; }

        public void FailNext(Exception failure) => _failure = failure;

        public async Task<int> CompactAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            if (Interlocked.Exchange(ref _failure, null) is { } failure) throw failure;
            if (WaitForCancellation) await Task.Delay(Timeout.Infinite, ct);
            return _counts.TryDequeue(out var count) ? count : 0;
        }

        /// <summary>Waits until <paramref name="count"/> compactions have started (within 10 s).</summary>
        public async Task WaitForCallsAsync(int count)
        {
            for (var i = 0; i < 1_000 && Calls < count; i++)
                await Task.Delay(10);

            Calls.Should().BeGreaterThanOrEqualTo(count);
        }
    }
}
