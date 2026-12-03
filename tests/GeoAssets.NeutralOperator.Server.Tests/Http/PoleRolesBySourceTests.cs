using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Providers;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests.Http;

/// <summary>
/// XD01-566, through this host's occupancy routes: with no <c>Workflow:Occupancy:PoleAssetTypeIds</c>, a target is a pole by
/// the <c>occupiable-support</c> role of its asset type in the catalog of its order's source — read from the kernel's root for a
/// kernel order and through the gateway with the silo's <c>X-Tenant-Domain</c> for a silo order, as the service caller, once per
/// source while cached. A catalog that cannot answer is <c>503 occupancy.catalog-unavailable</c>, never a 500 or a
/// "not a pole"; the deprecated key still makes a pole without any read.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class PoleRolesBySourceTests
{
    private const string Silo = "coelba.local";
    private const string AssetTypesPath = "/api/geoassets/asset-types";

    /// <summary>Names the kernel as the source where the pole type carries its role.</summary>
    private const string Kernel = "kernel";

    private static readonly AssetType Support = new() { Id = new Guid("00000000-0000-0000-0000-000000000004"), Name = "Poste", Roles = [OccupancyAssetTypeRoles.OccupiableSupport] };
    private static readonly AssetType Plain = new() { Id = new Guid("00000000-0000-0000-0000-000000000001"), Name = "Transformador" };

    private static readonly Dictionary<string, string?> CoelbaOwnedByTheOwner = new(StringComparer.Ordinal)
    {
        ["ServiceOrders:SiloSources:0:TenantDomain"] = Silo,
        ["ServiceOrders:SiloSources:0:OrganizationId"] = TestIdentities.OwnerOrganization.ToString("D"),
    };

    private static List<RecordedRequest> AssetTypeReads(NeutralOperatorHost host) =>
        [.. host.Kernel.Requests.Where(r => string.Equals(r.Path, AssetTypesPath, StringComparison.Ordinal))];

    /// <summary>A host whose targets are all of <see cref="Support"/>, the pole type only where <paramref name="poleSource"/> says so.</summary>
    private static Task<NeutralOperatorHost> StartAsync(string? poleSource, Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>(CoelbaOwnedByTheOwner, StringComparer.Ordinal);
        foreach (var (key, value) in extra ?? []) settings[key] = value;

        return NeutralOperatorHost.StartAsync(
            configureKernel: kernel =>
            {
                kernel.TargetAssetTypeId = Support.Id.ToString();
                kernel.AssetTypes[""] = string.Equals(poleSource, Kernel, StringComparison.Ordinal) ? [Plain, Support] : [Plain];
                kernel.AssetTypes[Silo] = string.Equals(poleSource, Silo, StringComparison.Ordinal) ? [Plain, Support] : [Plain];
            },
            settings: settings);
    }

    /// <summary>Creates <paramref name="orderId"/> on <paramref name="source"/> with one target, and returns that target's id.</summary>
    private static async Task<string> OrderWithATargetAsync(HttpClient owner, string orderId, string? source)
    {
        var created = await owner.PostAsJsonAsync(
            NeutralOperatorApi.Route("service-orders"),
            new { id = orderId, title = orderId, orderTypeId = NeutralOperatorApi.PoleWork, sourceTenantDomain = source });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        (await owner.ApplyAsync(orderId, "pole-1")).StatusCode.Should().Be(HttpStatusCode.OK);

        var targets = await (await owner.GetTargetsAsync(orderId)).ReadJsonAsync();
        return targets.GetProperty("items")[0].GetProperty("id").GetString()!;
    }

    private static Task<HttpResponseMessage> OccupancyAsync(HttpClient client, string orderId, string targetId) =>
        client.GetAsync(NeutralOperatorApi.Route($"service-orders/{orderId}/targets/{Uri.EscapeDataString(targetId)}/occupancy"));

    [Fact]
    public async Task ASiloOrdersTarget_IsAPoleByTheSilosRoles_ReadThroughTheGateway_AsTheServiceCaller_OncePerSource()
    {
        await using var host = await StartAsync(poleSource: Silo);
        using var owner = host.ClientFor("owner-admin");
        var target = await OrderWithATargetAsync(owner, "no-roles-silo-1", Silo);

        var first = await (await OccupancyAsync(owner, "no-roles-silo-1", target)).ReadJsonAsync();
        (await OccupancyAsync(owner, "no-roles-silo-1", target)).StatusCode.Should().Be(HttpStatusCode.OK);

        first.GetProperty("poleFeatureId").GetString().Should().Be("pole-1");
        var read = AssetTypeReads(host).Should().ContainSingle("the second check is served from the cache").Subject;
        read.Host.Should().Be("gateway.test");
        read.Headers.GetValueOrDefault(TenantDomain.Header).Should().Be(Silo);
        read.Authorization.Should().Be($"Bearer {FakeServiceAuthTokenProvider.Token}", "catalog metadata is read as the service caller, not the user");
    }

    [Fact]
    public async Task AKernelOrdersTarget_IsAPoleByTheKernelsRoles_ReadFromTheKernelsRoot_WithNoTenantDomain()
    {
        await using var host = await StartAsync(poleSource: Kernel);
        using var owner = host.ClientFor("owner-admin");
        var target = await OrderWithATargetAsync(owner, "no-roles-kernel-1", source: null);

        (await OccupancyAsync(owner, "no-roles-kernel-1", target)).StatusCode.Should().Be(HttpStatusCode.OK);

        var read = AssetTypeReads(host).Should().ContainSingle().Subject;
        read.Host.Should().Be("kernel.test");
        read.Headers.Should().NotContainKey(TenantDomain.Header);
        read.Authorization.Should().Be($"Bearer {FakeServiceAuthTokenProvider.Token}");
    }

    [Fact]
    public async Task ASiloOrdersTarget_WhoseTypeIsAPoleOnlyInTheKernel_IsNotAPole()
    {
        await using var host = await StartAsync(poleSource: Kernel);
        using var owner = host.ClientFor("owner-admin");
        var target = await OrderWithATargetAsync(owner, "no-roles-silo-2", Silo);

        var body = await (await OccupancyAsync(owner, "no-roles-silo-2", target))
            .ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, OccupancyProblemCodes.NotAPole);

        body.GetProperty("assetTypeId").GetString().Should().Be(Support.Id.ToString());
        AssetTypeReads(host).Should().ContainSingle().Which.Host.Should().Be("gateway.test");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASiloCatalogThatCannotAnswer_Is503CatalogUnavailable_AndNothingIsStaged(bool unreachable)
    {
        var fault = unreachable ? KernelFault.Unreachable : KernelFault.ServerError;
        await using var host = await StartAsync(poleSource: Silo);
        using var owner = host.ClientFor("owner-admin");
        var target = await OrderWithATargetAsync(owner, "no-roles-silo-3", Silo);
        host.Kernel.AssetTypesFault = fault;

        var staged = await owner.PutAsJsonAsync(
            NeutralOperatorApi.Route($"service-orders/no-roles-silo-3/targets/{Uri.EscapeDataString(target)}/occupancy-changes"),
            new { changes = new[] { new { kind = 0, slotIndex = 1, status = 1, occupantOrganizationId = TestIdentities.OccupantOne, cableDiameterMm = 12.5, cableLoadDaN = 30 } } });

        var body = await staged.ShouldBeProblemAsync(HttpStatusCode.ServiceUnavailable, OccupancyProblemCodes.CatalogUnavailable);
        body.GetProperty("detail").GetString().Should().Contain(Silo);
        (await DatabaseProbe.ValueAsync(host.ConnectionString, """SELECT COUNT(*)::text AS "Value" FROM neutral_operator."ServiceOrderOccupancyChangeSets" """))
            .Should().Be("0");
    }

    [Fact]
    public async Task TheDeprecatedPoleAssetTypeIds_StillMakeAPole_WithoutReadingAnyCatalog()
    {
        await using var host = await StartAsync(
            poleSource: null,
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["Workflow:Occupancy:PoleAssetTypeIds:0"] = Support.Id.ToString().ToUpperInvariant() });
        using var owner = host.ClientFor("owner-admin");
        var target = await OrderWithATargetAsync(owner, "no-roles-legacy-1", Silo);
        host.Kernel.AssetTypesFault = KernelFault.Unreachable;

        (await OccupancyAsync(owner, "no-roles-legacy-1", target)).StatusCode.Should().Be(HttpStatusCode.OK);

        AssetTypeReads(host).Should().BeEmpty();
    }
}
