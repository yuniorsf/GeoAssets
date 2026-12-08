using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// XD01-619: the gateway forwards only <c>/api/field-service/**</c> to this host; any other <c>/api/**</c> path goes to the
/// kernel. So every API route the real <c>Program</c> maps, with every module on, must sit under that one prefix.
/// </summary>
public sealed class FieldServiceRoutePrefixTests
{
    private const string GatewayPrefix = "/api/field-service/";

    private static readonly string[] ModuleToggles =
        ["SapPm", "Totvs", "Sienge", "Electrical", "Sanitation", "NeutralPole", "Isp"];

    private static WebApplicationFactory<GeoCoreAssetQueryAdapter> CreateFactory() =>
        new WebApplicationFactory<GeoCoreAssetQueryAdapter>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Testing");
            host.UseSetting("ConnectionStrings:FieldService",
                "Host=localhost;Port=1;Database=fieldservice_route_test;Username=boot;Password=boot;Timeout=1");
            foreach (var module in ModuleToggles)
                host.UseSetting($"Modules:{module}:Enabled", "true");
        });

    private static List<string> ApiRoutes(WebApplicationFactory<GeoCoreAssetQueryAdapter> factory) =>
        [.. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => "/" + (e.RoutePattern.RawText ?? string.Empty).TrimStart('/'))
            .Where(p => p.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)];

    [Fact]
    public void EveryApiRoute_IsUnderTheGatewaysFieldServicePrefix()
    {
        using var factory = CreateFactory();

        var routes = ApiRoutes(factory);

        routes.Should().NotBeEmpty();
        routes.Where(r => !r.StartsWith(GatewayPrefix, StringComparison.Ordinal)).Should().BeEmpty(
            "the gateway sends any other /api/** path to the kernel, so a route outside {0} is unreachable through it", GatewayPrefix);
    }

    [Theory]
    [InlineData("/api/field-service/contractor-us-ledger")]
    [InlineData("/api/field-service/contractor-governance-portal/")]
    [InlineData("/api/field-service/erp/sap-webuy/")]
    [InlineData("/api/field-service/erp/totvs/sync")]
    [InlineData("/api/field-service/erp/sienge/sync")]
    [InlineData("/api/field-service/topology/traverse")]
    [InlineData("/api/field-service/dispatch/advisory-plan")]
    public void TheMovedRouteGroups_AreMappedUnderTheFieldServicePrefix(string route)
    {
        using var factory = CreateFactory();

        ApiRoutes(factory).Should().Contain(r => r.StartsWith(route, StringComparison.Ordinal));
    }
}
