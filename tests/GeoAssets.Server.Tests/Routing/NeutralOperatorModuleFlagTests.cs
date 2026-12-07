using FluentAssertions;
using GeoAssets.Hosting.Abstractions;
using GeoAssets.Identity.Authorization.Modules;
using GeoAssets.NeutralOperator.Application;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.NeutralOperator.Application.SharedUse;
using GeoAssets.NeutralOperator.Modules;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Registry;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Server.Tests.Routing;

/// <summary>
/// The kernel without the NeutralOperator vertical (XD01-382, AC6; XD01-404): the real <c>Program</c> boots, exposes no NeutralOperator
/// route (shared-use dispatch, occupancy staging, GIS export, tenant portal) and registers nothing of the vertical (context, ports, order
/// types, descriptors, permissions, handlers). The kernel-hosted module — the rollback of the cut-over to
/// <c>GeoAssets.NeutralOperator.Server</c> — is gone, so listing <c>neutral-operator</c> in <c>GeoAssets:Modules</c> fails the startup
/// like any unknown module id.
/// </summary>
[Trait("Category", "RouteInventory")]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class NeutralOperatorModuleFlagTests
{
    private static readonly string[] NeutralOperatorRouteMarkers = ["/shared-use", "/occupancy", "/export/gis", "tenant-portal"];

    private static async Task<List<string>> RoutePatternsAsync(IServiceProvider services) =>
        [.. services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? string.Empty)];

    private static bool IsNeutralOperatorRoute(string pattern) =>
        NeutralOperatorRouteMarkers.Any(marker => pattern.Contains(marker, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task WithoutTheModule_TheKernelBoots_AndExposesNoNeutralOperatorRoute()
    {
        var services = await ServerHostFixture.GetNeutralOperatorDisabledServicesAsync();

        services.GetRequiredService<GeoAssetsModuleCatalog>().Modules.Select(m => m.Id).Should().NotContain(NeutralOperatorModule.ModuleId);
        var patterns = await RoutePatternsAsync(services);
        patterns.Where(IsNeutralOperatorRoute).Should().BeEmpty("shared-use, occupancy, GIS export and the tenant portal are the vertical's");
        patterns.Should().Contain("/api/workflow/service-orders", "the chassis' generic routes stay in the kernel");
    }

    [Fact]
    public async Task WithoutTheModule_TheKernelRegistersNothingOfTheVertical()
    {
        var services = await ServerHostFixture.GetNeutralOperatorDisabledServicesAsync();
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;

        provider.GetService<NeutralOperatorDbContext>().Should().BeNull();
        provider.GetService<IPoleOccupancyReader>().Should().BeNull();
        provider.GetService<IOrderOccupancyStagingService>().Should().BeNull();
        provider.GetService<ISharedUseDispatchService>().Should().BeNull();
        provider.GetService<IClandestineAttachmentService>().Should().BeNull();
        provider.GetServices<IOrderActionHandler>().Select(h => h.GetType().Namespace).Should().NotContain(
            ns => ns != null && ns.StartsWith("GeoAssets.NeutralOperator", StringComparison.Ordinal));
        provider.GetServices<IModulePermissionContributor>().Should().NotContain(c => string.Equals(c.VerticalId, NeutralOperatorModule.ModuleId, StringComparison.Ordinal));
        provider.GetRequiredService<IOrderTypeDescriptorRegistry>().GetAll().Should().NotContain(d => string.Equals(d.VerticalId, NeutralOperatorModule.ModuleId, StringComparison.Ordinal));
        var registry = provider.GetRequiredService<OrderTypeRegistry>();
        var present = new[] { SharedUseOrderTypes.PoleWorkId, SharedUseOrderTypes.OccupantNoticeId, ClandestineAttachmentOrderTypes.ClandestineNoticeId, TenantAttachmentRequestOrderTypes.AttachmentRequestId }
            .Where(id => registry.Find(id) is not null);
        present.Should().BeEmpty("the vertical's order types are registered by its module only");
    }

    [Theory]
    [InlineData("postgres-spatial", "neutral-operator")]
    [InlineData("neutral-operator")]
    public async Task ListingNeutralOperator_FailsTheStartup_NamingTheKnownIds(params string[] modules)
    {
        await using var factory = await ServerHostFixture.CreateUnstartedFactoryAsync(modules);

        var act = () => factory.Services;

        var messages = Flatten(act.Should().Throw<Exception>().Which).ToList();
        messages.Should().Contain(message => message.Contains($"Unknown GeoAssets module id '{NeutralOperatorModule.ModuleId}'", StringComparison.Ordinal));
        messages.Should().Contain(message => message.Contains("Known ids: postgres-spatial.", StringComparison.Ordinal));
        messages.Should().Contain(message => message.Contains("GeoAssets:Modules", StringComparison.Ordinal));
    }

    private static IEnumerable<string> Flatten(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException!)
        {
            yield return current.Message;
            if (current.InnerException is null) yield break;
        }
    }
}
