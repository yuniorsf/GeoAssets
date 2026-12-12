using GeoAssets.Workflow.Orders;

namespace GeoAssets.FieldService.FieldWork;

/// <summary>
/// The upstream CTO repair order (XD01-654): spawned by the FTTH drop-install transition route when a drop's optical
/// budget fails because the CTO port itself reads below <see cref="GeoAssets.Core.Services.OpticalBudgetVerificationService.CtoMinDbm"/>
/// (<see cref="UpstreamCtoRepairOrderSpawner.SpawnRequestedRepair"/>). It is field-crew work, so it runs on
/// <see cref="FieldWorkWorkflowGraph"/> under a <c>field-work</c> id: dispatch schedules it and may send it to a contractor
/// (XD01-641), and the crew works it on the device through the field-work routes like any field-work order. Its action
/// permissions and creation policies are unrestricted, as <see cref="FieldWorkOrderTypes"/>' are.
/// </summary>
public static class CtoRepairOrderTypes
{
    public const string CtoRepairId = "field-work-cto-repair";

    public static OrderType Create() =>
        FieldWorkWorkflowGraph.BuildOrderType(CtoRepairId, "Upstream CTO Repair",
            "Repair of the CTO feeding a FTTH drop whose port read below the optical budget's minimum.");

    public static void RegisterAll(OrderTypeRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Register(Create());
    }
}
