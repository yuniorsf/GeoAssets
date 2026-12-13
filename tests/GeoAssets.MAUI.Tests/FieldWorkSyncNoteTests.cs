using FluentAssertions;
using GeoAssets.MAUI.Services.FieldWork;
using GeoAssets.Shared.Services.Offline;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>XD01-671: the field-work page's note about the last action after a sync, its own or a background one.</summary>
public sealed class FieldWorkSyncNoteTests
{
    private static LocalFieldWorkAction Queued(string? lastError = null) => new(
        Guid.NewGuid(), SequenceNumber: 1, ServiceOrderId: "order-1", FromStatus: "OnSite", ToStatus: "InProgress",
        Attributes: new Dictionary<string, string>(StringComparer.Ordinal), DeviceLongitude: null, DeviceLatitude: null,
        RecordedAtUtc: new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc), AttemptCount: lastError is null ? 0 : 1, LastError: lastError);

    [Fact]
    public void AnActionNoLongerQueued_WasSent_AndNothingIsLeftToWaitFor()
    {
        FieldWorkSyncNote.Of(null).Should().Be((FieldWorkSyncNote.Sent, (string?)null));
        FieldWorkSyncNote.IsWaiting(null).Should().BeFalse();
    }

    [Fact]
    public void AnActionTheServerRefused_SaysSo_WithTheServersReason_AndIsNotWaitedFor()
    {
        var refused = Queued("Device is 812 m from the work site.");

        FieldWorkSyncNote.Of(refused).Should().Be((FieldWorkSyncNote.Refused, (string?)"Device is 812 m from the work site."));
        FieldWorkSyncNote.IsWaiting(refused).Should().BeFalse();
    }

    [Fact]
    public void AnActionStillQueuedWithoutAnError_WaitsForTheNetwork()
    {
        var waiting = Queued();

        FieldWorkSyncNote.Of(waiting).Should().Be((FieldWorkSyncNote.Waiting, (string?)null));
        FieldWorkSyncNote.IsWaiting(waiting).Should().BeTrue();
    }
}
