using FluentAssertions;
using GeoAssets.Shared.Services.Offline;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>XD01-644: start-up, on-demand and reconnect syncs share one coordinator that never runs two at once.</summary>
public sealed class OfflineSyncCoordinatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);

    private readonly HeldSyncClient _client = new();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly OfflineSyncCoordinator _coordinator;

    public OfflineSyncCoordinatorTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILocalServiceOrderStore, InMemoryServiceOrderStore>();
        services.AddSingleton<ILocalActionOutbox, InMemoryActionOutbox>();
        services.AddSingleton<ILocalSyncCursorStore, InMemorySyncCursorStore>();
        services.AddSingleton<IFieldServiceSyncClient>(_client);
        services.AddSingleton<TimeProvider>(_clock);
        services.AddScoped<MauiSyncGateway>();
        _coordinator = new OfflineSyncCoordinator(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), _clock, NullLogger<OfflineSyncCoordinator>.Instance);
    }

    [Fact]
    public async Task ARequestWhileASyncRuns_JoinsIt_InsteadOfStartingAnother()
    {
        _client.Hold();

        var first = _coordinator.SyncAsync(OfflineSyncReason.OnDemand);
        var second = _coordinator.SyncAsync(OfflineSyncReason.Reconnected);
        var third = _coordinator.SyncAsync(OfflineSyncReason.OnDemand);

        second.Should().BeSameAs(first);
        third.Should().BeSameAs(first);
        _coordinator.IsRunning.Should().BeTrue();
        _client.Release();
        (await first).Reason.Should().Be(OfflineSyncReason.OnDemand);
        _client.Pulls.Should().Be(1, "one sync ran for the three requests");
        _coordinator.IsRunning.Should().BeFalse();
    }

    [Fact]
    public async Task ARequestAfterARunEnds_SyncsAgain()
    {
        await _coordinator.SyncAsync(OfflineSyncReason.OnDemand);

        await _coordinator.SyncAsync(OfflineSyncReason.OnDemand);

        _client.Pulls.Should().Be(2);
    }

    [Fact]
    public async Task TheStartupSync_RunsOnce_PerAppRun()
    {
        _coordinator.TryStartSignInSync(out var startup).Should().BeTrue();
        (await startup).Reason.Should().Be(OfflineSyncReason.Startup);

        _coordinator.TryStartSignInSync(out _).Should().BeFalse("the sign-in state settling again must not sync again");
        _client.Pulls.Should().Be(1);
    }

    [Fact]
    public async Task TheStartupSync_DuringAReconnectSync_JoinsIt()
    {
        _client.Hold();
        var reconnect = _coordinator.SyncAsync(OfflineSyncReason.Reconnected);

        _coordinator.TryStartSignInSync(out var startup).Should().BeTrue();

        startup.Should().BeSameAs(reconnect);
        _client.Release();
        await reconnect;
        _client.Pulls.Should().Be(1);
    }

    [Fact]
    public async Task ARunThatGetsThrough_IsRemembered_WithItsTime()
    {
        var run = await _coordinator.SyncAsync(OfflineSyncReason.OnDemand);

        run.Succeeded.Should().BeTrue();
        _coordinator.LastRun.Should().BeSameAs(run);
        _coordinator.LastSucceededAt.Should().Be(Now);
    }

    [Fact]
    public async Task AFailedRun_RecordsItsError_KeepsTheLastSuccess_AndTheNextRequestRunsAgain()
    {
        await _coordinator.SyncAsync(OfflineSyncReason.OnDemand);
        _clock.Advance(TimeSpan.FromMinutes(5));
        _client.Failure = new HttpRequestException("No route to host");

        var failed = await _coordinator.SyncAsync(OfflineSyncReason.OnDemand);

        failed.Succeeded.Should().BeFalse();
        failed.Error.Should().Be("No route to host");
        _coordinator.LastSucceededAt.Should().Be(Now, "the earlier success stays the last one");
        _client.Failure = null;
        (await _coordinator.SyncAsync(OfflineSyncReason.OnDemand)).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task ARun_RaisesChanged_WhenItStartsAndWhenItEnds()
    {
        var raised = 0;
        _coordinator.Changed += (_, _) => raised++;

        await _coordinator.SyncAsync(OfflineSyncReason.OnDemand);

        raised.Should().Be(2);
    }
}
