using FluentAssertions;
using GeoAssets.Core.Services;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.NeutralOperator.UI.Services.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Tests.Services.Offline;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.FieldWork;

/// <summary>XD01-653: a FTTH checklist step on a real order on the device is recorded as an offline action.</summary>
public sealed class FtthChecklistRecorderTests
{
    private static readonly FtthDropInstallChecklistService Checklist = new(
        FtthDropInstallOrderTypes.Create(), new OrderType { Id = "cto-repair", DisplayName = "CTO Repair", InitialStateKey = "Open" });

    private readonly InMemoryServiceOrderStore _orders = new();
    private readonly InMemoryFieldWorkActionQueue _actions = new();
    private readonly FtthChecklistRecorder _recorder;

    public FtthChecklistRecorderTests() =>
        _recorder = new FtthChecklistRecorder(_orders, new FieldWorkActionRecorder(_orders, _actions, new OrderTypeRegistry(), TimeProvider.System));

    private Task OnDeviceAsync(string status, Dictionary<string, string>? attributes = null, string orderTypeId = FtthDropInstallOrderTypes.FtthDropInstallId) =>
        _orders.UpsertAsync(new ServiceOrder
        {
            Id = "ftth-1",
            Title = "Drop for cli-1",
            OrderTypeId = orderTypeId,
            Status = status,
            OrganizationId = Guid.NewGuid(),
            Attributes = attributes ?? [],
        });

    [Fact]
    public async Task AStepThatAdvances_IsQueuedWithItsAnswersAndNewStatus_AndAppliedOnTheDevice()
    {
        await OnDeviceAsync(FtthDropInstallStatus.CtoPortTest);

        var outcome = await _recorder.RecordStepAsync("ftth-1", o => Checklist.RecordCtoReading(o, -18.0, TimeProvider.System));

        outcome.Advanced.Should().BeTrue();
        var action = (await _actions.GetPendingInOrderAsync()).Should().ContainSingle().Subject;
        action.Id.Should().Be(outcome.ActionId!.Value);
        action.FromStatus.Should().Be(FtthDropInstallStatus.CtoPortTest);
        action.ToStatus.Should().Be(FtthDropInstallStatus.DropLaunch);
        action.Attributes.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>(FtthDropInstallChecklistAttributes.CtoReadingDbmKey, "-18"));
        (await _orders.GetAsync("ftth-1"))!.Status.Should().Be(FtthDropInstallStatus.DropLaunch);
    }

    [Fact]
    public async Task AStepRefusedForItsAnswers_RecordsNothing()
    {
        await OnDeviceAsync(FtthDropInstallStatus.DropLaunch);

        var outcome = await _recorder.RecordStepAsync("ftth-1", o => Checklist.RecordTagScan(o, "!!", TimeProvider.System));

        outcome.ActionId.Should().BeNull();
        outcome.Explanation.Should().NotBeNullOrEmpty();
        (await _actions.GetPendingInOrderAsync()).Should().BeEmpty();
        (await _orders.GetAsync("ftth-1"))!.Status.Should().Be(FtthDropInstallStatus.DropLaunch);
    }

    [Fact]
    public async Task AReadingThatNeedsAnUpstreamRepair_IsRecordedWithTheRequest_WithoutMovingTheOrderOrCreatingARepairOrder()
    {
        await OnDeviceAsync(FtthDropInstallStatus.TagAffixed, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [FtthDropInstallChecklistAttributes.CtoFeatureIdKey] = "cto-1",
            [FtthDropInstallChecklistAttributes.CtoReadingDbmKey] = (OpticalBudgetVerificationService.CtoMinDbm - 1.0).ToString(System.Globalization.CultureInfo.InvariantCulture),
        });

        var outcome = await _recorder.RecordStepAsync("ftth-1", o => Checklist.RecordPtoReadingAndVerifyBudget(o, -20.0, TimeProvider.System));

        outcome.UpstreamRepairRequested.Should().BeTrue();
        outcome.Explanation.Should().NotBeNullOrEmpty();
        outcome.Advanced.Should().BeFalse();
        var action = (await _actions.GetPendingInOrderAsync()).Should().ContainSingle().Subject;
        action.ToStatus.Should().Be(FtthDropInstallStatus.TagAffixed, "the reading is recorded where the order stands");
        action.Attributes.Should().Contain(FtthDropInstallTransitioner.OpmReadingPassedAttributeKey, "false")
            .And.Contain(FtthChecklistRecorder.UpstreamRepairRequestedKey, "true")
            .And.ContainKey(FtthDropInstallChecklistAttributes.PtoReadingDbmKey);
        (await _orders.GetAllAsync()).Should().ContainSingle("no CTO repair order is created on the device");
    }

    [Fact]
    public async Task CompletingWithoutEveryPhoto_IsRefused_AndRecordsNothing()
    {
        await OnDeviceAsync(FtthDropInstallStatus.OntProvisioned);

        var outcome = await _recorder.RecordStepAsync("ftth-1", o => Checklist.TryComplete(o, TimeProvider.System));

        outcome.ActionId.Should().BeNull();
        outcome.Explanation.Should().Contain("Missing required evidence photo");
        (await _actions.GetPendingInOrderAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task AnOrderThatIsNotAFtthDropInstall_IsRefused()
    {
        await OnDeviceAsync(FieldWorkStatus.InProgress, orderTypeId: FieldWorkOrderTypes.FieldWorkId);

        var outcome = await _recorder.RecordStepAsync("ftth-1", o => Checklist.RecordCtoArrival(o, TimeProvider.System));

        outcome.ActionId.Should().BeNull();
        outcome.Explanation.Should().Contain("not on this device");
    }
}
