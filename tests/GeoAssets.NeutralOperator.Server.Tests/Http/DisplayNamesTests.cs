using System.Text.Json;
using FluentAssertions;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests.Http;

/// <summary>
/// XD01-683 through this host's routes: a target's occupancy names its pole (<c>poleAlias</c>, the target's alias) and the
/// organizations on it (<c>organizationNames</c>), a shared-use plan names its recipients (<c>occupantOrganizationName</c>) and
/// the poles of its skipped entries (<c>poleAlias</c>) — the names read from the kernel's
/// <c>POST /api/identity/display-names</c> once per response, never once per organization.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class DisplayNamesTests
{
    private const string Order = "no-names-1";
    private const string DisplayNamesPath = "/api/identity/display-names";

    private static readonly Dictionary<string, string?> PolesByType = new(StringComparer.Ordinal)
    {
        ["Workflow:Occupancy:PoleAssetTypeIds:0"] = "pole",
    };

    private static async Task<(NeutralOperatorHost Host, HttpClient Owner)> StartAsync()
    {
        var host = await NeutralOperatorHost.StartAsync(
            configureKernel: kernel =>
            {
                kernel.OrganizationNames[TestIdentities.OwnerOrganization] = "Distribuidora Dona";
                kernel.OrganizationNames[TestIdentities.OccupantOne] = "Provedor Um";
                kernel.OrganizationNames[TestIdentities.OccupantTwo] = "Provedor Dois";
            },
            settings: PolesByType);
        var owner = host.ClientFor("owner-admin");
        await owner.CreateOrderAsync(Order);
        await owner.ApplyAsync(Order, "pole-1", "pole-2");
        await OccupancySeed.OccupyAsync(host.ConnectionString, TestIdentities.OwnerOrganization, "pole-1", TestIdentities.OccupantOne);
        await OccupancySeed.OccupyAsync(host.ConnectionString, TestIdentities.OwnerOrganization, "pole-2", TestIdentities.OccupantOne, TestIdentities.OccupantTwo, null);
        return (host, owner);
    }

    private static int DisplayNameLookups(NeutralOperatorHost host) => host.Kernel.To(HttpMethod.Post, DisplayNamesPath).Count;

    private static async Task<string> TargetIdAsync(HttpClient owner, string featureId)
    {
        var targets = await (await owner.GetTargetsAsync(Order)).ReadJsonAsync();
        return targets.GetProperty("items").EnumerateArray()
            .Single(t => string.Equals(t.GetProperty("featureId").GetString(), featureId, StringComparison.Ordinal))
            .GetProperty("id").GetString()!;
    }

    private static Dictionary<Guid, string> NamesOf(JsonElement organizationNames) =>
        organizationNames.EnumerateObject().ToDictionary(p => Guid.Parse(p.Name), p => p.Value.GetString()!);

    [Fact]
    public async Task TargetOccupancy_NamesThePoleAndEveryOrganizationOnIt_InOneLookup()
    {
        var (host, owner) = await StartAsync();
        await using var _ = host;
        using var __ = owner;
        var targetId = await TargetIdAsync(owner, "pole-2");
        var before = DisplayNameLookups(host);

        var view = await (await owner.GetAsync(
            NeutralOperatorApi.Route($"service-orders/{Order}/targets/{Uri.EscapeDataString(targetId)}/occupancy"))).ReadJsonAsync();

        view.GetProperty("poleAlias").GetString().Should().Be("pole-2", "the stubbed ledger names each target after its feature");
        NamesOf(view.GetProperty("organizationNames")).Should().BeEquivalentTo(new Dictionary<Guid, string>
        {
            [TestIdentities.OwnerOrganization] = "Distribuidora Dona",
            [TestIdentities.OccupantOne] = "Provedor Um",
            [TestIdentities.OccupantTwo] = "Provedor Dois",
        });
        DisplayNameLookups(host).Should().Be(before + 1, "the view's organizations are resolved in one lookup");
        var asked = host.Kernel.To(HttpMethod.Post, DisplayNamesPath)[^1].Json;
        asked.GetProperty("organizationIds").EnumerateArray().Select(e => e.GetGuid())
            .Should().BeEquivalentTo([TestIdentities.OwnerOrganization, TestIdentities.OccupantOne, TestIdentities.OccupantTwo]);
        asked.GetProperty("userIds").GetArrayLength().Should().Be(0, "only organizations are asked for");
    }

    [Fact]
    public async Task DispatchPlan_NamesEveryRecipient_InOneLookup()
    {
        var (host, owner) = await StartAsync();
        await using var _ = host;
        using var __ = owner;
        var before = DisplayNameLookups(host);

        var plan = await (await owner.GetAsync(NeutralOperatorApi.Route($"service-orders/{Order}/shared-use/dispatch-plan"))).ReadJsonAsync();

        plan.GetProperty("recipients").GetProperty("items").EnumerateArray()
            .Select(r => (r.GetProperty("occupantOrganizationId").GetGuid(), r.GetProperty("occupantOrganizationName").GetString()))
            .Should().BeEquivalentTo([(TestIdentities.OccupantOne, "Provedor Um"), (TestIdentities.OccupantTwo, "Provedor Dois")]);
        DisplayNameLookups(host).Should().Be(before + 1, "the recipients are named in one lookup");
    }

    [Fact]
    public async Task DispatchPlan_ARecipientTheKernelCannotName_HasNoName()
    {
        var (host, owner) = await StartAsync();
        await using var _ = host;
        using var __ = owner;
        host.Kernel.OrganizationNames.TryRemove(TestIdentities.OccupantTwo, out var ___);

        var plan = await (await owner.GetAsync(NeutralOperatorApi.Route($"service-orders/{Order}/shared-use/dispatch-plan"))).ReadJsonAsync();

        var unnamed = plan.GetProperty("recipients").GetProperty("items").EnumerateArray()
            .Single(r => r.GetProperty("occupantOrganizationId").GetGuid() == TestIdentities.OccupantTwo);
        (unnamed.TryGetProperty("occupantOrganizationName", out var name) ? name.GetString() : null).Should().BeNull();
    }

    [Fact]
    public async Task SkippedEntries_NameTheirPole()
    {
        var (host, owner) = await StartAsync();
        await using var _ = host;
        using var __ = owner;

        var skipped = await (await owner.GetAsync(
            NeutralOperatorApi.Route($"service-orders/{Order}/shared-use/dispatch-plan/skipped-entries"))).ReadJsonAsync();

        var entry = skipped.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        entry.GetProperty("poleFeatureId").GetString().Should().Be("pole-2");
        entry.GetProperty("poleAlias").GetString().Should().Be("pole-2");
    }
}
