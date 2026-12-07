using FluentAssertions;
using GeoAssets.Workflow.Registry;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Server.Tests.Routing;

/// <summary>
/// Acceptance for XD01-369: the real <c>Program</c> registers the kernel's order-type descriptor registry. No in-process module
/// publishes into it since XD01-404 — the verticals publish theirs over the wire (NeutralOperator.Server's descriptor:
/// <c>PublishedDescriptorsTests</c> in its own suite) — so it starts empty.
/// </summary>
[Trait("Category", "RouteInventory")]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class OrderTypeDescriptorHostTests
{
    [Fact]
    public async Task ServerHost_Registry_HasNoDescriptors_UntilAVerticalPublishesOne()
    {
        var services = await ServerHostFixture.GetNeutralOperatorDisabledServicesAsync();

        services.GetRequiredService<IOrderTypeDescriptorRegistry>().GetAll().Should().BeEmpty();
    }
}
