namespace GeoAssets.Workflow.Orders;

/// <summary>Which merged read an <see cref="UnavailableWorkflowSource"/> was left out of.</summary>
public enum WorkflowSourceRead
{
    /// <summary>The order types (<see cref="IOrderTypeRepository.GetAllAsync"/>).</summary>
    OrderTypes,

    /// <summary>A list of service orders (<see cref="IServiceOrderReader.GetAllAsync"/> and the other lists not narrowed to one order type).</summary>
    ServiceOrders,
}
