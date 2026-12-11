using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Components.Offline;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Shared.Tests.Services.Offline;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Offline;

/// <summary>XD01-644: the sync panel shows the outbox's state and syncs on demand.</summary>
public sealed class SyncStatusPanelTests : BunitContext
{
    private sealed class KeyLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => key;
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    private readonly InMemoryActionOutbox _outbox = new();
    private readonly HeldSyncClient _client = new();

    public SyncStatusPanelTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());
        Services.AddSingleton<ILocalServiceOrderStore, InMemoryServiceOrderStore>();
        Services.AddSingleton<ILocalActionOutbox>(_outbox);
        Services.AddSingleton<ILocalSyncCursorStore, InMemorySyncCursorStore>();
        Services.AddSingleton<IFieldServiceSyncClient>(_client);
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.Zero)));
        Services.AddScoped<MauiSyncGateway>();
        Services.AddSingleton(NullLogger<OfflineSyncCoordinator>.Instance);
        Services.AddSingleton(sp => new OfflineSyncCoordinator(
            sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<TimeProvider>(), NullLogger<OfflineSyncCoordinator>.Instance));
    }

    private static LocalOutboxEntry Entry(string orderId, long sequence, int attempts = 0, string? error = null) =>
        new(Guid.NewGuid(), sequence, orderId, "{}", new DateTime(2026, 12, 11, 14, 0, 0, DateTimeKind.Utc), attempts, error);

    [Fact]
    public void Shows_ThePendingCount_AndEachFailedEntryWithItsError()
    {
        _outbox.Seed(Entry("census-1", 1));
        _outbox.Seed(Entry("census-2", 2, attempts: 3, error: "Conflict: modified by another writer"));

        var cut = Render<SyncStatusPanel>();

        cut.Find("[data-test=pending-count]").TextContent.Should().Be("2");
        var failed = cut.Find("[data-test=failed-entry]");
        failed.GetAttribute("data-order-id").Should().Be("census-2");
        failed.TextContent.Should().Contain("3").And.Contain("Conflict: modified by another writer");
        cut.Find("[data-test=last-succeeded]").TextContent.Should().Be("sync.never");
    }

    [Fact]
    public void SyncNow_IsDisabledWhileASyncRuns_AndShowsTheLastSuccessAfterward()
    {
        _client.Hold();
        var cut = Render<SyncStatusPanel>();

        cut.Find("[data-test=sync-now]").Click();

        cut.WaitForAssertion(() => cut.Find("[data-test=sync-now]").HasAttribute("disabled").Should().BeTrue());
        _client.Release();
        cut.WaitForAssertion(() => cut.Find("[data-test=sync-now]").HasAttribute("disabled").Should().BeFalse());
        cut.Find("[data-test=last-succeeded]").TextContent.Should().NotBe("sync.never");
        _client.Pulls.Should().Be(1);
    }

    [Fact]
    public void AFailedSync_ShowsItsError()
    {
        _client.Failure = new HttpRequestException("No route to host");
        var cut = Render<SyncStatusPanel>();

        cut.Find("[data-test=sync-now]").Click();

        cut.WaitForAssertion(() => cut.Find("[data-test=last-error]").TextContent.Should().Contain("No route to host"));
    }

    [Fact]
    public async Task QueuedFieldWorkActions_CountAsWaiting_AndARefusedOneIsListedWithItsTransitionAndReason()
    {
        var actions = new InMemoryFieldWorkActionQueue();
        Services.AddSingleton<ILocalFieldWorkActionQueue>(actions);
        var at = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
        var arrive = new LocalFieldWorkAction(Guid.NewGuid(), 1, "fw-1", "EnRoute", "OnSite", new Dictionary<string, string>(StringComparer.Ordinal), null, null, at);
        await actions.EnqueueAsync(arrive);
        await actions.EnqueueAsync(arrive with { Id = Guid.NewGuid(), SequenceNumber = 2, FromStatus = "OnSite", ToStatus = "InProgress" });
        await actions.MarkFailedAsync(arrive.Id, "Outside the geofence.");

        var cut = Render<SyncStatusPanel>();

        cut.Find("[data-test=pending-count]").TextContent.Should().Be("2");
        var failed = cut.Find("[data-test=failed-action]");
        failed.TextContent.Should().Contain("fw-1").And.Contain("EnRoute → OnSite").And.Contain("Outside the geofence.");
    }

    [Fact]
    public async Task PhotosWaitingForUpload_CountAsWaiting_AndARefusedOneIsListedWithItsStageItemAndReason()
    {
        var staging = new InMemoryMediaStagingStore();
        Services.AddSingleton<ILocalMediaStagingStore>(staging);
        var at = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
        var waiting = new LocalMediaStagingEntry(Guid.NewGuid(), "fw-1", "photos/a.jpg", at, 0, false, "Before", "US-EL-014");
        var refused = waiting with { Id = Guid.NewGuid(), LocalFilePath = "photos/b.jpg", Stage = "After" };
        await staging.StageAsync(waiting);
        await staging.StageAsync(refused);
        await staging.MarkUploadFailedAsync(refused.Id, "The photo's signature does not verify.", refused: true);

        var cut = Render<SyncStatusPanel>();

        cut.Find("[data-test=pending-count]").TextContent.Should().Be("1", "a refused photo is no longer waiting");
        var failed = cut.Find("[data-test=failed-photo]");
        failed.TextContent.Should().Contain("fw-1").And.Contain("After").And.Contain("US-EL-014")
            .And.Contain("sync.photoRefused").And.Contain("The photo's signature does not verify.");
    }
}
