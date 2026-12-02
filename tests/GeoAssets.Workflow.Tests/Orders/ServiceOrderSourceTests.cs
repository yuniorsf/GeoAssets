using FluentAssertions;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.Workflow.Tests.Orders;

/// <summary>
/// XD01-519 (ADR-003 D1) — a service order's feature source: none (the kernel's features) anywhere, a distributor silo only
/// on a host that lists it (<see cref="ServiceOrderSiloSource"/>), and only for the organization that owns the silo.
/// </summary>
public class ServiceOrderSourceTests
{
    private static readonly Guid Coelba = new("dac0be00-5d01-4bab-b499-8a9f000154d2");
    private static readonly Guid Cemar = new("9f9861c9-2d99-4a7c-9cfa-c56ee64ea4ea");

    private static readonly ServiceOrderSiloSource[] Silos =
    [
        new() { TenantDomain = "coelba.local", OrganizationId = Coelba },
        new() { TenantDomain = "cemar.local", OrganizationId = Cemar },
    ];

    private static ServiceOrder Order(string? source, Guid organizationId) => new()
    {
        Id = "ord-519",
        Title = "Poles",
        OrganizationId = organizationId,
        SourceTenantDomain = source,
        CreatedBy = "creator",
        Attributes = { ["scopeId"] = "district-1" },
    };

    [Fact]
    public void ForCreation_NoSource_IsStoredAsIs_OnAnyHost()
    {
        var order = Order(null, Coelba);

        ServiceOrderSource.ForCreation(order, Silos).Should().BeSameAs(order);
        ServiceOrderSource.ForCreation(order, []).Should().BeSameAs(order);
    }

    [Fact]
    public void ForCreation_ListedSilo_OwnedByTheOrdersOrganization_IsStoredAsIs()
    {
        var order = Order("coelba.local", Coelba);

        ServiceOrderSource.ForCreation(order, Silos).Should().BeSameAs(order);
    }

    [Fact]
    public void ForCreation_ListedSilo_NamedInAnotherCase_IsStoredWithTheListedSpelling()
    {
        var order = Order("COELBA.Local", Coelba);

        var stored = ServiceOrderSource.ForCreation(order, Silos);

        stored.Should().NotBeSameAs(order);
        stored.SourceTenantDomain.Should().Be("coelba.local");
        stored.Should().BeEquivalentTo(order, o => o.Excluding(x => x.SourceTenantDomain));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("coelba.local/tiles")]
    [InlineData("-coelba.local")]
    [InlineData("coelba..local")]
    public void ForCreation_SourceThatIsNotAHostName_IsInvalid(string source)
    {
        var act = () => ServiceOrderSource.ForCreation(Order(source, Coelba), Silos);

        var refusal = act.Should().Throw<ServiceOrderSourceException>().Which;
        refusal.Code.Should().Be(ServiceOrderSource.InvalidCode);
        refusal.OrderId.Should().Be("ord-519");
        refusal.SourceTenantDomain.Should().Be(source);
    }

    [Fact]
    public void ForCreation_SiloOnAHostThatListsNone_IsUnsupported()
    {
        var act = () => ServiceOrderSource.ForCreation(Order("coelba.local", Coelba), []);

        act.Should().Throw<ServiceOrderSourceException>().Which.Code.Should().Be(ServiceOrderSource.UnsupportedCode);
    }

    [Fact]
    public void ForCreation_SiloTheHostDoesNotList_IsUnsupported()
    {
        var act = () => ServiceOrderSource.ForCreation(Order("cepisa.local", Coelba), Silos);

        act.Should().Throw<ServiceOrderSourceException>().Which.Code.Should().Be(ServiceOrderSource.UnsupportedCode);
    }

    [Theory]
    [InlineData("cemar.local")]
    [InlineData("CEMAR.LOCAL")]
    public void ForCreation_ListedSilo_OwnedByAnotherOrganization_IsNotOwned(string source)
    {
        var act = () => ServiceOrderSource.ForCreation(Order(source, Coelba), Silos);

        act.Should().Throw<ServiceOrderSourceException>().Which.Code.Should().Be(ServiceOrderSource.NotOwnedCode);
    }

    [Fact]
    public void ForCreation_ListedSilo_OrderWithoutAnOrganization_IsNotOwned()
    {
        var act = () => ServiceOrderSource.ForCreation(Order("coelba.local", Guid.Empty), Silos);

        act.Should().Throw<ServiceOrderSourceException>().Which.Code.Should().Be(ServiceOrderSource.NotOwnedCode);
    }

    [Fact]
    public void ForCreation_AfterTheOrganizationIsStamped_KeepsTheSource()
    {
        var stamped = ServiceOrderOrganization.ForCreation(Order("coelba.local", Guid.Empty), Coelba);

        stamped.SourceTenantDomain.Should().Be("coelba.local", "stamping the creator's organization copies the order whole");
        ServiceOrderSource.ForCreation(stamped, Silos).Should().BeSameAs(stamped);
    }

    [Fact]
    public void CopyWithSource_ChangesOnlyTheSource()
    {
        var order = Order("coelba.local", Coelba);

        var copy = order.CopyWithSource(null);

        copy.SourceTenantDomain.Should().BeNull();
        copy.Should().BeEquivalentTo(order, o => o.Excluding(x => x.SourceTenantDomain));
    }

    [Fact]
    public void IServiceOrder_SourceTenantDomain_IsTheOrders()
    {
        IServiceOrder order = Order("coelba.local", Coelba);

        order.SourceTenantDomain.Should().Be("coelba.local");
    }

    [Fact]
    public void ForCreation_NullArguments_Throw()
    {
        var noOrder = () => ServiceOrderSource.ForCreation(null!, Silos);
        var noSilos = () => ServiceOrderSource.ForCreation(Order(null, Coelba), null!);

        noOrder.Should().Throw<ArgumentNullException>();
        noSilos.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Exception_Constructors()
    {
        new ServiceOrderSourceException().Code.Should().BeEmpty();
        new ServiceOrderSourceException("m").Message.Should().Be("m");
        var inner = new InvalidOperationException();
        new ServiceOrderSourceException("m", inner).InnerException.Should().BeSameAs(inner);
    }
}
