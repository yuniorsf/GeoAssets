using FluentAssertions;
using GeoAssets.Identity.Directory;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.Server.Tests.DisplayNames;

/// <summary>
/// XD01-682: <see cref="ServiceOrderDisplayNames.HydrateAsync"/> names every id of every served order — creator, assignee,
/// organization, each dispatch's dispatcher and user/organization target, each action's performer — through one directory call
/// for the whole response (one per <see cref="IdentityDisplayNameRequest.MaxIds"/> ids beyond that), never one per order.
/// </summary>
public sealed class ServiceOrderDisplayNamesTests
{
    private const string Ada = "a0a0a0a0-0000-4000-8000-000000000682";
    private const string Bob = "b0b0b0b0-0000-4000-8000-000000000682";
    private const string Eve = "e0e0e0e0-0000-4000-8000-000000000682";
    private static readonly Guid Coelba = new("c0c0c0c0-0000-4000-8000-000000000682");
    private static readonly Guid Isp = new("d0d0d0d0-0000-4000-8000-000000000682");
    private static readonly DateTime At = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

    private static RecordingDisplayNameDirectory Directory() => new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Ada] = "Ada Lovelace", [Bob] = "Bob Builder", [Eve] = "Eve Field" },
        new Dictionary<Guid, string> { [Coelba] = "COELBA", [Isp] = "Fibra Rápida" });

    private static ServiceOrder Order(string id, string createdBy = Ada, string? assignedTo = null, Guid? organizationId = null) => new()
    {
        Id = id,
        Title = id,
        CreatedBy = createdBy,
        AssignedTo = assignedTo,
        OrganizationId = organizationId ?? Coelba,
        CreatedAt = At,
    };

    [Fact]
    public async Task ManyOrders_AreResolvedInExactlyOneDirectoryCall_WithEveryIdOnce()
    {
        var directory = Directory();
        var orders = Enumerable.Range(0, 40)
            .Select(i => Order($"o-{i}", createdBy: i % 2 == 0 ? Ada : Bob, assignedTo: Eve, organizationId: i % 3 == 0 ? Isp : Coelba))
            .ToList<IServiceOrder>();

        await ServiceOrderDisplayNames.HydrateAsync(orders, directory, CancellationToken.None);

        var request = directory.Requests.Should().ContainSingle().Subject;
        request.UserIds.Should().BeEquivalentTo([Ada, Bob, Eve]);
        request.OrganizationIds.Should().BeEquivalentTo([Coelba, Isp]);
        orders.Cast<ServiceOrder>().Should().OnlyContain(o => o.AssignedToName == "Eve Field");
        ((ServiceOrder)orders[0]).CreatedByName.Should().Be("Ada Lovelace");
        ((ServiceOrder)orders[0]).OrganizationName.Should().Be("Fibra Rápida");
        ((ServiceOrder)orders[1]).CreatedByName.Should().Be("Bob Builder");
        ((ServiceOrder)orders[1]).OrganizationName.Should().Be("COELBA");
    }

    [Fact]
    public async Task NoOrders_CallNoDirectory()
    {
        var directory = Directory();

        await ServiceOrderDisplayNames.HydrateAsync([], directory, CancellationToken.None);

        directory.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AnOrderWithNothingToName_CallsNoDirectory()
    {
        var directory = Directory();
        var order = new ServiceOrder { Id = "o-1", CreatedBy = "", OrganizationId = Guid.Empty, CreatedAt = At };

        await ServiceOrderDisplayNames.HydrateAsync([order], directory, CancellationToken.None);

        directory.Requests.Should().BeEmpty();
        order.CreatedByName.Should().BeNull();
        order.OrganizationName.Should().BeNull();
    }

    [Fact]
    public async Task MoreIdsThanOneRequestHolds_AreSentInChunksOfAtMostMaxIds()
    {
        var directory = Directory();
        var orders = Enumerable.Range(0, IdentityDisplayNameRequest.MaxIds + 1)
            .Select(i => Order($"o-{i}", createdBy: Guid.NewGuid().ToString()))
            .Append(Order("named", createdBy: Ada, organizationId: Isp))
            .ToList<IServiceOrder>();

        await ServiceOrderDisplayNames.HydrateAsync(orders, directory, CancellationToken.None);

        directory.Requests.Should().HaveCount(2);
        directory.Requests.Should().OnlyContain(r => r.UserIds.Count <= IdentityDisplayNameRequest.MaxIds
            && r.OrganizationIds.Count <= IdentityDisplayNameRequest.MaxIds);
        directory.Requests.SelectMany(r => r.UserIds).Should().HaveCount(IdentityDisplayNameRequest.MaxIds + 2).And.OnlyHaveUniqueItems();
        var named = (ServiceOrder)orders[^1];
        named.CreatedByName.Should().Be("Ada Lovelace", "names from every chunk are applied");
        named.OrganizationName.Should().Be("Fibra Rápida");
    }

    [Fact]
    public async Task Dispatches_NameTheirDispatcher_AndAUserOrOrganizationTarget_ButNoOtherTarget()
    {
        var order = Order("o-1");
        order.Dispatches.Add(new OrderDispatch(Eve, DispatchTargetType.User, Ada, At, "to the field"));
        order.Dispatches.Add(new OrderDispatch(Isp.ToString(), DispatchTargetType.Organization, Bob, At));
        order.Dispatches.Add(new OrderDispatch("crew-7", DispatchTargetType.Group, Ada, At));

        await ServiceOrderDisplayNames.HydrateAsync([order], Directory(), CancellationToken.None);

        order.Dispatches[0].TargetDisplayName.Should().Be("Eve Field");
        order.Dispatches[0].DispatchedByName.Should().Be("Ada Lovelace");
        order.Dispatches[0].Note.Should().Be("to the field", "the record is replaced with every other member kept");
        order.Dispatches[1].TargetDisplayName.Should().Be("Fibra Rápida");
        order.Dispatches[1].DispatchedByName.Should().Be("Bob Builder");
        order.Dispatches[2].TargetDisplayName.Should().BeNull();
        order.Dispatches[2].DispatchedByName.Should().Be("Ada Lovelace");
    }

    [Fact]
    public async Task AnOrganizationDispatchTarget_IsAskedForAsAnOrganization_NotAsAUser()
    {
        var directory = Directory();
        var order = Order("o-1", organizationId: Coelba);
        order.Dispatches.Add(new OrderDispatch(Isp.ToString(), DispatchTargetType.Organization, Ada, At));

        await ServiceOrderDisplayNames.HydrateAsync([order], directory, CancellationToken.None);

        var request = directory.Requests.Should().ContainSingle().Subject;
        request.OrganizationIds.Should().BeEquivalentTo([Coelba, Isp]);
        request.UserIds.Should().NotContain(Isp.ToString());
    }

    [Fact]
    public async Task Actions_NameTheirPerformer_AndNonGuidActorsStayUnnamed()
    {
        var order = Order("o-1", createdBy: "bss-webhook", assignedTo: "dispatch-agent");
        order.ActionLog.Add(new OrderActionLog(OrderAction.Accept, "bss-webhook", At));
        order.ActionLog.Add(new OrderActionLog(OrderAction.Annotate, Bob, At, "checked") { ActorKind = ActorKind.Human });
        order.Dispatches.Add(new OrderDispatch(Eve, DispatchTargetType.User, "dispatch-agent", At) { ActorKind = ActorKind.Agent });

        await ServiceOrderDisplayNames.HydrateAsync([order], Directory(), CancellationToken.None);

        order.CreatedByName.Should().BeNull();
        order.AssignedToName.Should().BeNull();
        order.ActionLog[0].PerformedByName.Should().BeNull();
        order.ActionLog[1].PerformedByName.Should().Be("Bob Builder");
        order.ActionLog[1].Comment.Should().Be("checked");
        order.Dispatches[0].DispatchedByName.Should().BeNull();
        order.Dispatches[0].TargetDisplayName.Should().Be("Eve Field");
        order.Dispatches[0].ActorKind.Should().Be(ActorKind.Agent);
        order.OrganizationName.Should().Be("COELBA");
    }

    [Fact]
    public async Task ADirectoryThatNamesNothing_LeavesEveryNameNull()
    {
        var order = Order("o-1", assignedTo: Eve);
        order.ActionLog.Add(new OrderActionLog(OrderAction.Accept, Ada, At));

        await ServiceOrderDisplayNames.HydrateAsync([order], new NoIdentityDisplayNameDirectory(), CancellationToken.None);

        order.CreatedByName.Should().BeNull();
        order.AssignedToName.Should().BeNull();
        order.OrganizationName.Should().BeNull();
        order.ActionLog[0].PerformedByName.Should().BeNull();
    }

    [Fact]
    public async Task TheCallersCancellation_ReachesTheDirectory()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => ServiceOrderDisplayNames.HydrateAsync([Order("o-1")], Directory(), cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
