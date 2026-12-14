using GeoAssets.Identity.Directory;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// Fills the display fields of the orders a route serves (XD01-682): <see cref="ServiceOrder.CreatedByName"/>,
/// <see cref="ServiceOrder.AssignedToName"/>, <see cref="ServiceOrder.OrganizationName"/>, each dispatch's
/// <see cref="OrderDispatch.DispatchedByName"/> and <see cref="OrderDispatch.TargetDisplayName"/> (a user or an
/// organization target) and each action's <see cref="OrderActionLog.PerformedByName"/>. Every id of every order is resolved
/// in one <see cref="IIdentityDisplayNameDirectory.ResolveAsync"/> (one per <see cref="IdentityDisplayNameRequest.MaxIds"/>
/// ids beyond that), none when there is nothing to resolve. The names are set in place on <see cref="ServiceOrder"/>
/// instances — the dispatch and action records replaced in their lists — and are never persisted.
/// </summary>
public static class ServiceOrderDisplayNames
{
    /// <summary>Resolves and sets the display fields of <paramref name="orders"/>.</summary>
    public static async Task HydrateAsync(
        IReadOnlyCollection<IServiceOrder> orders, IIdentityDisplayNameDirectory directory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(orders);
        ArgumentNullException.ThrowIfNull(directory);

        var userIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var organizationIds = new HashSet<Guid>();
        foreach (var order in orders)
            Collect(order, userIds, organizationIds);

        if (userIds.Count == 0 && organizationIds.Count == 0)
            return;

        var names = await directory
            .ResolveDistinctAsync(userIds, organizationIds.Select(id => (Guid?)id), ct)
            .ConfigureAwait(false);
        foreach (var order in orders)
        {
            if (order is ServiceOrder serviceOrder)
                Apply(serviceOrder, names);
        }
    }

    private static void Collect(IServiceOrder order, HashSet<string> userIds, HashSet<Guid> organizationIds)
    {
        AddUser(userIds, order.CreatedBy);
        AddUser(userIds, order.AssignedTo);
        AddOrganization(organizationIds, order.OrganizationId);

        foreach (var dispatch in order.Dispatches)
        {
            AddUser(userIds, dispatch.DispatchedBy);
            switch (dispatch.TargetType)
            {
                case DispatchTargetType.User:
                    AddUser(userIds, dispatch.TargetId);
                    break;
                case DispatchTargetType.Organization when Guid.TryParse(dispatch.TargetId, out var organizationId):
                    AddOrganization(organizationIds, organizationId);
                    break;
            }
        }

        foreach (var action in order.ActionLog)
            AddUser(userIds, action.PerformedBy);
    }

    private static void AddUser(HashSet<string> userIds, string? userId)
    {
        if (!string.IsNullOrWhiteSpace(userId))
            userIds.Add(userId);
    }

    private static void AddOrganization(HashSet<Guid> organizationIds, Guid organizationId)
    {
        if (organizationId != Guid.Empty)
            organizationIds.Add(organizationId);
    }

    private static void Apply(ServiceOrder order, IdentityDisplayNames names)
    {
        order.CreatedByName = names.UserName(order.CreatedBy);
        order.AssignedToName = names.UserName(order.AssignedTo);
        order.OrganizationName = names.OrganizationName(order.OrganizationId);

        for (var i = 0; i < order.Dispatches.Count; i++)
        {
            var dispatch = order.Dispatches[i];
            order.Dispatches[i] = dispatch with
            {
                DispatchedByName = names.UserName(dispatch.DispatchedBy),
                TargetDisplayName = dispatch.TargetType switch
                {
                    DispatchTargetType.User => names.UserName(dispatch.TargetId),
                    DispatchTargetType.Organization when Guid.TryParse(dispatch.TargetId, out var organizationId)
                        => names.OrganizationName(organizationId),
                    _ => null,
                },
            };
        }

        for (var i = 0; i < order.ActionLog.Count; i++)
        {
            var action = order.ActionLog[i];
            order.ActionLog[i] = action with { PerformedByName = names.UserName(action.PerformedBy) };
        }
    }
}
