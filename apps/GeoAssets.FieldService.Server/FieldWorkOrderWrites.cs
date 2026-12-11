using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// The write of a field-work order change made through a crew or dispatch route (XD01-640, XD01-641): the order under
/// the caller's RowVersion and its action-log entry, in one transaction.
/// </summary>
internal static class FieldWorkOrderWrites
{
    /// <summary>
    /// Saves <paramref name="changed"/> under the caller's <paramref name="rowVersion"/> and appends
    /// <paramref name="entry"/> to its action log in one transaction, then answers the saved order: the save gives the row
    /// a new RowVersion that UpdateAsync doesn't hand back, and the caller's next change must present that one (XD01-622).
    /// The entry's resulting status is the one just saved, so its append is a same-state change. The order is read back
    /// untracked: after two writes of one row, the RowVersion answered is the database's, not one a tracked entity last
    /// read back.
    /// </summary>
    public static Task<ServiceOrder> SaveWithActionAsync(
        IServiceOrderRepository serviceOrders, ServiceOrderDbContext db, ServiceOrder changed, byte[] rowVersion,
        OrderActionLog entry, CancellationToken ct) =>
        SaveWithActionAsync(serviceOrders, db, changed, rowVersion, entry, alsoWrite: null, ct);

    /// <summary>
    /// As <see cref="SaveWithActionAsync(IServiceOrderRepository, ServiceOrderDbContext, ServiceOrder, byte[], OrderActionLog, CancellationToken)"/>,
    /// with <paramref name="alsoWrite"/>, when given, writing in the same transaction (XD01-652: the photo the change
    /// records).
    /// </summary>
    public static async Task<ServiceOrder> SaveWithActionAsync(
        IServiceOrderRepository serviceOrders, ServiceOrderDbContext db, ServiceOrder changed, byte[] rowVersion,
        OrderActionLog entry, Func<CancellationToken, Task>? alsoWrite, CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await serviceOrders.UpdateAsync(CopyWithRowVersion(changed, rowVersion), ct).ConfigureAwait(false);
            await serviceOrders.AppendActionAsync(changed.Id, entry, ct).ConfigureAwait(false);
            if (alsoWrite is not null)
                await alsoWrite(ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }

        db.ChangeTracker.Clear();
        return await serviceOrders.GetByIdAsync(changed.Id, ct).ConfigureAwait(false) as ServiceOrder
            ?? throw new KeyNotFoundException($"ServiceOrder '{changed.Id}' not found after its change.");
    }

    private static ServiceOrder CopyWithRowVersion(ServiceOrder source, byte[] rowVersion) => new()
    {
        Id = source.Id,
        RowVersion = rowVersion,
        Title = source.Title,
        Description = source.Description,
        OrderTypeId = source.OrderTypeId,
        Status = source.Status,
        Priority = source.Priority,
        CreatedBy = source.CreatedBy,
        AssignedTo = source.AssignedTo,
        OrganizationId = source.OrganizationId,
        CreatedAt = source.CreatedAt,
        UpdatedAt = source.UpdatedAt,
        ScheduledAt = source.ScheduledAt,
        CompletedAt = source.CompletedAt,
        Attributes = source.Attributes,
        Features = source.Features,
        SelectionSpec = source.SelectionSpec,
        FeatureIds = source.FeatureIds,
        ParentOrderId = source.ParentOrderId,
    };
}
