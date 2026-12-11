using GeoAssets.Core.Services;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-641: which of a contractor's mirrored grants a dispatch of one of its distributor's orders relies on. A grant
/// applies when the order's organization issued it for service orders of the order's type. A scoped grant reaches only
/// the orders carrying its scope, so the dispatch stamps the order with it; an organization-wide one already reaches
/// every such order and needs no scope.
/// </summary>
internal sealed record ContractorDispatchGrant(ContractorDispatchGrantOutcome Outcome, string? ScopeId)
{
    public static ContractorDispatchGrant For(IReadOnlyList<WorkflowOrgGrant> contractorGrants, IServiceOrder order)
    {
        ArgumentNullException.ThrowIfNull(contractorGrants);
        ArgumentNullException.ThrowIfNull(order);

        var distributor = order.OrganizationId.ToString();
        var applying = contractorGrants
            .Where(g => string.Equals(g.ResourceOrganizationId, distributor, StringComparison.OrdinalIgnoreCase)
                     && OrganizationGrantMatching.CoversResourceType(g.ResourceType, nameof(ServiceOrder))
                     && OrganizationGrantMatching.CoversOrderType(g.OrderTypeIds, order.OrderTypeId))
            .ToList();

        if (applying.Count == 0)
            return new(ContractorDispatchGrantOutcome.NotGranted, null);

        if (applying.Exists(g => string.IsNullOrWhiteSpace(g.ScopeId)))
            return new(ContractorDispatchGrantOutcome.Granted, null);

        var scopes = applying.Select(g => g.ScopeId!).Distinct(StringComparer.Ordinal).ToList();
        return scopes.Count == 1
            ? new(ContractorDispatchGrantOutcome.Granted, scopes[0])
            : new(ContractorDispatchGrantOutcome.Ambiguous, null);
    }
}
