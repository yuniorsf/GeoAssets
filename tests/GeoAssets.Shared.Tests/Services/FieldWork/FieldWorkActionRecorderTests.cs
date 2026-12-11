using FluentAssertions;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Tests.Services.Offline;
using GeoAssets.Workflow.Orders;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.FieldWork;

/// <summary>XD01-651: a field-work transition is recorded on the device's order and queued as an action, online or not.</summary>
public sealed class FieldWorkActionRecorderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    private readonly InMemoryServiceOrderStore _orders = new();
    private readonly InMemoryFieldWorkActionQueue _actions = new();
    private readonly FieldWorkActionRecorder _recorder;

    public FieldWorkActionRecorderTests() =>
        _recorder = new FieldWorkActionRecorder(_orders, _actions, new OrderTypeRegistry(), new FakeTimeProvider(Now));

    private Task SeedAsync(string status, string orderTypeId = FieldWorkOrderTypes.FieldWorkId) =>
        _orders.UpsertAsync(new ServiceOrder { Id = "fw-1", Title = "fw-1", OrderTypeId = orderTypeId, Status = status, RowVersion = [7] });

    [Fact]
    public async Task ATransition_IsAppliedOnTheDevice_AndQueuedWithItsAttributesAndPoint()
    {
        await SeedAsync(FieldWorkStatus.EnRoute);

        var recording = await _recorder.RecordAsync("fw-1", FieldWorkStatus.OnSite,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["note"] = "gate locked" }, -46.6, -23.5);

        recording.Recorded.Should().BeTrue();
        var stored = (await _orders.GetAsync("fw-1"))!;
        stored.Status.Should().Be(FieldWorkStatus.OnSite);
        stored.Attributes.Should().Contain("note", "gate locked");
        var action = (await _actions.GetPendingInOrderAsync()).Should().ContainSingle().Subject;
        action.Id.Should().Be(recording.ActionId!.Value);
        action.Should().BeEquivalentTo(new
        {
            ServiceOrderId = "fw-1",
            FromStatus = FieldWorkStatus.EnRoute,
            ToStatus = FieldWorkStatus.OnSite,
            DeviceLongitude = -46.6,
            DeviceLatitude = -23.5,
            RecordedAtUtc = Now.UtcDateTime,
        });
        action.Attributes.Should().Contain("note", "gate locked");
    }

    [Fact]
    public async Task Completing_StampsCompletedAt_OnTheDevicesCopy()
    {
        await SeedAsync(FieldWorkStatus.InProgress);

        await _recorder.RecordAsync("fw-1", FieldWorkStatus.Completed);

        (await _orders.GetAsync("fw-1"))!.CompletedAt.Should().Be(Now.UtcDateTime);
    }

    [Fact]
    public async Task AnEdgeTheGraphDoesNotHave_IsRefused_AndNothingIsStoredOrQueued()
    {
        await SeedAsync(FieldWorkStatus.Dispatched);

        var recording = await _recorder.RecordAsync("fw-1", FieldWorkStatus.Completed);

        recording.Recorded.Should().BeFalse();
        recording.RefusalReason.Should().Contain(FieldWorkStatus.Dispatched).And.Contain(FieldWorkStatus.Completed);
        (await _orders.GetAsync("fw-1"))!.Status.Should().Be(FieldWorkStatus.Dispatched);
        (await _actions.GetPendingInOrderAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ASameStatusAction_RecordsAMeasurement_WithoutMovingTheOrder()
    {
        await SeedAsync(FieldWorkStatus.InProgress);
        var measurements = FieldWorkMeasurements.Append(
            new Dictionary<string, string>(StringComparer.Ordinal), new FieldWorkMeasurement("groundResistance", 4.2, "ohm", Now.UtcDateTime));

        var recording = await _recorder.RecordAsync("fw-1", FieldWorkStatus.InProgress,
            new Dictionary<string, string>(StringComparer.Ordinal) { [FieldWorkMeasurements.AttributeKey] = measurements });

        recording.Recorded.Should().BeTrue();
        var stored = (await _orders.GetAsync("fw-1"))!;
        stored.Status.Should().Be(FieldWorkStatus.InProgress);
        FieldWorkMeasurements.Read(stored.Attributes).Should().ContainSingle().Which.Key.Should().Be("groundResistance");
        (await _actions.GetPendingInOrderAsync()).Should().ContainSingle(a => a.FromStatus == a.ToStatus);
    }

    [Theory]
    [InlineData("missing", FieldWorkOrderTypes.FieldWorkId)]
    [InlineData("fw-1", "pole-census-inspection")]
    public async Task AnOrderNotOnTheDevice_OrNotOfAFieldWorkType_IsRefused(string orderId, string orderTypeId)
    {
        await SeedAsync(FieldWorkStatus.Dispatched, orderTypeId);

        var recording = await _recorder.RecordAsync(orderId, FieldWorkStatus.EnRoute);

        recording.Recorded.Should().BeFalse();
        (await _actions.GetPendingInOrderAsync()).Should().BeEmpty();
    }
}
