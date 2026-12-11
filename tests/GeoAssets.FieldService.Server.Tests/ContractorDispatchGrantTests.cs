using FluentAssertions;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.FieldService.Server;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using Xunit;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>XD01-641: which of a contractor's grants a dispatch of its distributor's order relies on.</summary>
public sealed class ContractorDispatchGrantTests
{
    private static readonly Guid Distributor = Guid.Parse("d1d1d1d1-0000-4000-8000-000000000641");
    private static readonly Guid OtherDistributor = Guid.Parse("d2d2d2d2-0000-4000-8000-000000000641");

    private static readonly ServiceOrder Order = new()
    {
        Id = "fw-1",
        OrderTypeId = FieldWorkOrderTypes.FieldWorkId,
        OrganizationId = Distributor,
    };

    private static WorkflowOrgGrant Grant(Guid issuer, string? scopeId, string? resourceType = "ServiceOrder", params string[] orderTypes) =>
        new(issuer.ToString(), resourceType, ["serviceorders:view"], RequiredRole: null, ScopeId: scopeId)
        {
            OrderTypeIds = orderTypes.Length > 0 ? orderTypes : [FieldWorkOrderTypes.FieldWorkId],
        };

    [Fact]
    public void AScopedGrant_IsGranted_WithItsScope()
    {
        var grant = ContractorDispatchGrant.For([Grant(Distributor, "bimbo")], Order);

        grant.Should().Be(new ContractorDispatchGrant(ContractorDispatchGrantOutcome.Granted, "bimbo"));
    }

    [Fact]
    public void AnOrganizationWideGrant_IsGranted_WithNoScope_EvenBesideAScopedOne()
    {
        var grant = ContractorDispatchGrant.For([Grant(Distributor, "bimbo"), Grant(Distributor, null)], Order);

        grant.Should().Be(new ContractorDispatchGrant(ContractorDispatchGrantOutcome.Granted, null));
    }

    [Fact]
    public void TwoGrantsOfOneScope_AreGranted_WithIt()
    {
        var grant = ContractorDispatchGrant.For([Grant(Distributor, "bimbo"), Grant(Distributor, "bimbo")], Order);

        grant.Should().Be(new ContractorDispatchGrant(ContractorDispatchGrantOutcome.Granted, "bimbo"));
    }

    [Fact]
    public void GrantsOfTwoScopes_AreAmbiguous()
    {
        var grant = ContractorDispatchGrant.For([Grant(Distributor, "north"), Grant(Distributor, "south")], Order);

        grant.Outcome.Should().Be(ContractorDispatchGrantOutcome.Ambiguous);
    }

    [Fact]
    public void GrantsOfAnotherDistributor_AnotherResourceType_OrAnotherOrderType_DoNotApply()
    {
        var grant = ContractorDispatchGrant.For(
            [Grant(OtherDistributor, "bimbo"), Grant(Distributor, "bimbo", resourceType: "Feature"), Grant(Distributor, "bimbo", orderTypes: "inspection")],
            Order);

        grant.Should().Be(new ContractorDispatchGrant(ContractorDispatchGrantOutcome.NotGranted, null));
    }

    [Fact]
    public void NoGrant_IsNotGranted()
    {
        ContractorDispatchGrant.For([], Order).Outcome.Should().Be(ContractorDispatchGrantOutcome.NotGranted);
    }
}
