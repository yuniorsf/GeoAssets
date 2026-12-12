using FluentAssertions;
using GeoAssets.Core.Services;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.Workflow.Tests.FieldWork;

/// <summary>XD01-274's AC: "Below −22.0 dBm at CTO auto-creates an upstream repair work order."</summary>
public class UpstreamCtoRepairOrderSpawnerTests
{
    private static readonly OrderType RepairOrderType = new() { Id = "cto-repair", DisplayName = "CTO Repair", InitialStateKey = "Open" };

    private static ServiceOrder DropOrder(string? scopeId = null) => new()
    {
        Id = "drop-1",
        Title = "Drop install — 123 Main St",
        OrganizationId = Guid.NewGuid(),
        CreatedBy = "tech-1",
        Attributes = scopeId is null ? [] : new Dictionary<string, string>(StringComparer.Ordinal) { ["scopeId"] = scopeId },
    };

    [Fact]
    public void BuildIfNeeded_ResultDoesNotRequireRepair_ReturnsNull()
    {
        var passingResult = OpticalBudgetVerificationService.Verify(-18.0, -18.2);

        var repairOrder = UpstreamCtoRepairOrderSpawner.BuildIfNeeded(passingResult, DropOrder(), "cto-1", RepairOrderType, TimeProvider.System);

        repairOrder.Should().BeNull();
    }

    [Fact]
    public void BuildIfNeeded_CtoBelowMinimum_BuildsChildOrderParentedToDrop()
    {
        var failingResult = OpticalBudgetVerificationService.Verify(-23.0, -20.0);
        var dropOrder = DropOrder();

        var repairOrder = UpstreamCtoRepairOrderSpawner.BuildIfNeeded(failingResult, dropOrder, "cto-1", RepairOrderType, TimeProvider.System);

        repairOrder.Should().NotBeNull();
        repairOrder!.ParentOrderId.Should().Be(dropOrder.Id);
        repairOrder.OrderTypeId.Should().Be(RepairOrderType.Id);
        repairOrder.OrganizationId.Should().Be(dropOrder.OrganizationId);
        repairOrder.Status.Should().Be(RepairOrderType.InitialStateKey);
        repairOrder.Attributes["ctoFeatureId"].Should().Be("cto-1");
        repairOrder.Attributes["opmViolationDetail"].Should().Be(failingResult.ViolationDetail);
    }

    [Fact]
    public void BuildIfNeeded_ParentHasScopeId_ChildInheritsIt()
    {
        var failingResult = OpticalBudgetVerificationService.Verify(-23.0, -20.0);
        var dropOrder = DropOrder(scopeId: "municipio-123");

        var repairOrder = UpstreamCtoRepairOrderSpawner.BuildIfNeeded(failingResult, dropOrder, "cto-1", RepairOrderType, TimeProvider.System);

        repairOrder!.Attributes["scopeId"].Should().Be("municipio-123");
    }

    [Fact]
    public void BuildIfNeeded_ParentHasNoScopeId_ChildHasNoScopeIdAttribute()
    {
        var failingResult = OpticalBudgetVerificationService.Verify(-23.0, -20.0);

        var repairOrder = UpstreamCtoRepairOrderSpawner.BuildIfNeeded(failingResult, DropOrder(), "cto-1", RepairOrderType, TimeProvider.System);

        repairOrder!.Attributes.Should().NotContainKey("scopeId");
    }

    // ── XD01-654: the repair the device's failed-reading action asks for ────

    private static readonly OrderType CtoRepair = CtoRepairOrderTypes.Create();

    private static ServiceOrder RequestingDrop(string cto, string pto, bool requested = true) => new()
    {
        Id = "drop-1",
        Title = "Drop install — 123 Main St",
        OrganizationId = Guid.NewGuid(),
        CreatedBy = "tech-1",
        Attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [FtthDropInstallChecklistAttributes.CtoFeatureIdKey] = "cto-7",
            [FtthDropInstallChecklistAttributes.CtoReadingDbmKey] = cto,
            [FtthDropInstallChecklistAttributes.PtoReadingDbmKey] = pto,
            [FtthDropInstallChecklistAttributes.UpstreamCtoRepairRequestedKey] = requested ? "true" : "false",
        },
    };

    [Fact]
    public void SpawnRequestedRepair_AFailedCtoReadingAsked_BuildsTheRepairWithItsReadings_AndRecordsItOnTheDrop()
    {
        var drop = RequestingDrop("-23.5", "-24");

        var repair = UpstreamCtoRepairOrderSpawner.SpawnRequestedRepair(drop, CtoRepair, TimeProvider.System);

        repair.Should().NotBeNull();
        repair!.OrderTypeId.Should().Be(CtoRepairOrderTypes.CtoRepairId);
        repair.Status.Should().Be(FieldWorkStatus.Draft);
        repair.ParentOrderId.Should().Be("drop-1");
        repair.OrganizationId.Should().Be(drop.OrganizationId);
        repair.Attributes.Should().Contain("ctoFeatureId", "cto-7")
            .And.Contain(FtthDropInstallChecklistAttributes.CtoReadingDbmKey, "-23.5")
            .And.Contain(FtthDropInstallChecklistAttributes.PtoReadingDbmKey, "-24");
        repair.Attributes["opmViolationDetail"].Should().Contain("below the documented minimum");
        drop.Attributes.Should().Contain(FtthDropInstallChecklistAttributes.UpstreamCtoRepairOrderIdKey, repair.Id);
    }

    [Fact]
    public void SpawnRequestedRepair_ADropThatHoldsARepairAlready_GetsNoOther()
    {
        var drop = RequestingDrop("-23.5", "-24");
        UpstreamCtoRepairOrderSpawner.SpawnRequestedRepair(drop, CtoRepair, TimeProvider.System);

        UpstreamCtoRepairOrderSpawner.SpawnRequestedRepair(drop, CtoRepair, TimeProvider.System).Should().BeNull();
    }

    [Theory]
    [InlineData("-18", "-18.2", true)]
    [InlineData("-18", "-26", true)]
    [InlineData("-23.5", "-24", false)]
    [InlineData("not-a-number", "-24", true)]
    [InlineData("-23.5", "NaN", true)]
    public void SpawnRequestedRepair_WithoutAFailedCtoReadingOrWithoutTheRequest_SpawnsNothing(string cto, string pto, bool requested)
    {
        var drop = RequestingDrop(cto, pto, requested);

        UpstreamCtoRepairOrderSpawner.SpawnRequestedRepair(drop, CtoRepair, TimeProvider.System).Should().BeNull();
        drop.Attributes.Should().NotContainKey(FtthDropInstallChecklistAttributes.UpstreamCtoRepairOrderIdKey);
    }

    [Fact]
    public void SpawnRequestedRepair_WithoutTheReadings_SpawnsNothing()
    {
        var drop = RequestingDrop("-23.5", "-24");
        drop.Attributes.Remove(FtthDropInstallChecklistAttributes.CtoReadingDbmKey);

        UpstreamCtoRepairOrderSpawner.SpawnRequestedRepair(drop, CtoRepair, TimeProvider.System).Should().BeNull();
    }

    [Fact]
    public void TheCtoRepairOrderType_IsAFieldWorkTypeOnTheFieldWorkGraph()
    {
        CtoRepair.Id.Should().StartWith(FieldWorkOrderTypes.FieldWorkId);
        CtoRepair.InitialStateKey.Should().Be(FieldWorkWorkflowGraph.InitialStateKey);
        CtoRepair.Transitions.Should().BeEquivalentTo(FieldWorkWorkflowGraph.Transitions);
        CtoRepair.ActionPermissions.Should().BeEmpty();
    }
}
