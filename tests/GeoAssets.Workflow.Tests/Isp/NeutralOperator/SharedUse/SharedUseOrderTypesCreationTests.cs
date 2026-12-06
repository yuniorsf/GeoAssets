using FluentAssertions;
using GeoAssets.NeutralOperator.Application.SharedUse;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using Xunit;

namespace GeoAssets.Workflow.Tests.Isp.NeutralOperator.SharedUse;

/// <summary>
/// XD01-600 — who creates the shared-use order types: a distributor's <c>OrderSupervisor</c> (no <c>features:edit</c>) as a
/// Supervisor or Administrator does; a field technician or a read-only user does not.
/// </summary>
public sealed class SharedUseOrderTypesCreationTests
{
    private static readonly OrderType PoleWork = SharedUseOrderTypes.CreatePoleWork();
    private static readonly OrderType OccupantNotice = SharedUseOrderTypes.CreateOccupantNotice();

    private static WorkflowPrincipal WithRole(string role) =>
        new("user-1", Guid.NewGuid().ToString(), [role], [], []);

    [Theory]
    [InlineData("OrderSupervisor")]
    [InlineData("Supervisor")]
    [InlineData("Administrator")]
    public void TheOrderingRoles_CreateBothTypes(string role)
    {
        var rules = new ServiceOrderRules();

        rules.CanCreate(WithRole(role), PoleWork).Should().BeTrue();
        rules.CanCreate(WithRole(role), OccupantNotice).Should().BeTrue();
    }

    [Theory]
    [InlineData("FieldTechnician")]
    [InlineData("ReadOnly")]
    [InlineData("IspTenant")]
    public void OtherRoles_CreateNeither(string role)
    {
        var rules = new ServiceOrderRules();

        rules.CanCreate(WithRole(role), PoleWork).Should().BeFalse();
        rules.CanCreate(WithRole(role), OccupantNotice).Should().BeFalse();
    }
}
