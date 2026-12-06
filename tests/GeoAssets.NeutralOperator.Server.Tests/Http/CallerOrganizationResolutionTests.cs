using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Targets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests.Http;

/// <summary>
/// XD01-565, over XD01-561's chassis tenant resolution (<c>AddKernelTenantContext</c>, <c>UseKernelCallerOrganization</c>): the
/// organization this host's data scope — its row-level security stamp and its stores' organization filters — is resolved for,
/// through its real routes and database:
/// <list type="bullet">
///   <item>a user whose token names no organization (an Entra CIAM token) has its identity record's, as the kernel answers it
///   for the token — and reads and writes there;</item>
///   <item>a token naming another organization than the identity record never reaches that organization: refused for reads
///   and writes alike where the kernel refuses it, else scoped to the recorded organization, never the token's (XD01-491);</item>
///   <item>an app-only <c>GeoAssets.ServiceCaller</c> is left unresolved (the scope host code enters, else none) and costs no
///   kernel identity call; its reads and writes are answered as without the resolution.</item>
/// </list>
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class CallerOrganizationResolutionTests
{
    private const string MePath = "/api/identity/me";
    private static readonly AssetType Pole = new() { Id = new Guid("00000000-0000-0000-0000-000000000004"), Name = "Poste", Roles = [OccupancyAssetTypeRoles.OccupiableSupport] };

    /// <summary>A host whose targets are kernel poles, with <see cref="TenantProbe"/> answering the request's tenant scope.</summary>
    private static Task<NeutralOperatorHost> StartAsync() =>
        NeutralOperatorHost.StartAsync(
            configureKernel: kernel =>
            {
                kernel.TargetAssetTypeId = Pole.Id.ToString();
                kernel.AssetTypes[""] = [Pole];
            },
            configureServices: services => services.AddTransient<IStartupFilter, TenantProbe>());

    private static async Task<string> OrderWithAPoleAsync(HttpClient client, string orderId)
    {
        (await client.CreateOrderAsync(orderId)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await client.ApplyAsync(orderId, "pole-1")).StatusCode.Should().Be(HttpStatusCode.OK);
        return (await (await client.GetTargetsAsync(orderId)).ReadJsonAsync()).GetProperty("items")[0].GetProperty("id").GetString()!;
    }

    private static Task<HttpResponseMessage> StageAsync(HttpClient client, string orderId, string targetId) =>
        client.PutAsJsonAsync(
            NeutralOperatorApi.Route($"service-orders/{orderId}/targets/{Uri.EscapeDataString(targetId)}/occupancy-changes"),
            new { changes = new[] { new { kind = 0, slotIndex = 1, status = 1, occupantOrganizationId = TestIdentities.OccupantOne, cableDiameterMm = 12.5, cableLoadDaN = 30 } } });

    private static Task<HttpResponseMessage> ChangeSetsAsync(HttpClient client, string orderId) =>
        client.GetAsync(NeutralOperatorApi.Route($"service-orders/{orderId}/occupancy-changes"));

    private static async Task<Guid> TenantOfAsync(HttpClient client)
    {
        var response = await client.GetAsync(new Uri(TenantProbe.Path, UriKind.Relative));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return Guid.Parse(await response.Content.ReadAsStringAsync());
    }

    private static Task<string> CountAsync(NeutralOperatorHost host, string sql) => DatabaseProbe.ValueAsync(host.ConnectionString, sql);

    private static int IdentityCallsWith(NeutralOperatorHost host, string token) =>
        host.Kernel.To(HttpMethod.Get, MePath).Count(r => string.Equals(r.Authorization, $"Bearer {token}", StringComparison.Ordinal));

    [Fact]
    public async Task AUserWhoseTokenNamesNoOrganization_WritesInItsMembershipOrganization()
    {
        await using var host = await StartAsync();
        using var member = host.ClientFor("member-admin");

        var target = await OrderWithAPoleAsync(member, "caller-org-1");
        var staged = await StageAsync(member, "caller-org-1", target);

        (await staged.ReadJsonAsync()).GetProperty("poleFeatureId").GetString().Should().Be("pole-1");
        (await TenantOfAsync(member)).Should().Be(TestIdentities.OwnerOrganization);
        (await CountAsync(host, """SELECT "OrganizationId"::text AS "Value" FROM "ServiceOrders" WHERE "Id" = 'caller-org-1'"""))
            .Should().Be(TestIdentities.OwnerOrganization.ToString());
        (await CountAsync(host, """SELECT "OrganizationId"::text AS "Value" FROM neutral_operator."ServiceOrderOccupancyChangeSets" """))
            .Should().Be(TestIdentities.OwnerOrganization.ToString(), "the change set is the membership organization's");
    }

    [Fact]
    public async Task AUserWhoseTokenNamesNoOrganization_ReadsWhatItsMembershipOrganizationStaged()
    {
        await using var host = await StartAsync();
        using var owner = host.ClientFor("owner-admin");
        using var member = host.ClientFor("member-admin");
        var target = await OrderWithAPoleAsync(owner, "caller-org-2");
        (await StageAsync(owner, "caller-org-2", target)).StatusCode.Should().Be(HttpStatusCode.OK);

        var read = await (await ChangeSetsAsync(member, "caller-org-2")).ReadJsonAsync();

        read.GetProperty("items").GetArrayLength().Should().Be(1, "the organization's filters scope the read to the membership organization");
        read.GetProperty("items")[0].GetProperty("targetId").GetString().Should().Be(target);
    }

    /// <summary>
    /// A kernel that maps the token's organization claim refuses a token naming another organization than the identity record
    /// (<c>403 organization.mismatch</c>, XD01-492) — so this host refuses the request too, for reads and writes alike, before
    /// anything is read or written. The kernel's refusal reaches the caller as the kernel answered it, <c>403
    /// organization.mismatch</c> — an access decision, not an outage (XD01-583; <c>503 kernel.unavailable</c> before).
    /// </summary>
    [Fact]
    public async Task ATokenTheKernelRefusesAsMismatched_IsRefusedForReadsAndWrites_AndNothingIsWritten()
    {
        await using var host = await StartAsync();
        using var owner = host.ClientFor("owner-admin");
        using var mismatched = host.ClientFor("mismatched-admin");
        var target = await OrderWithAPoleAsync(owner, "caller-org-3");

        HttpResponseMessage[] refused =
        [
            await mismatched.GetOrderAsync("caller-org-3"),
            await ChangeSetsAsync(mismatched, "caller-org-3"),
            await mismatched.GetAsync(new Uri(TenantProbe.Path, UriKind.Relative)),
            await StageAsync(mismatched, "caller-org-3", target),
            await mismatched.CreateOrderAsync("caller-org-4"),
        ];

        foreach (var response in refused)
            await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "organization.mismatch");
        (await CountAsync(host, """SELECT count(*)::text AS "Value" FROM "ServiceOrders" """)).Should().Be("1", "nothing was written");
        (await CountAsync(host, """SELECT count(*)::text AS "Value" FROM neutral_operator."ServiceOrderOccupancyChangeSets" """)).Should().Be("0");
    }

    /// <summary>
    /// A token claim only this host's claim mapping reads cannot move the caller to another organization (the XD01-491
    /// decision): the data scope is the organization the kernel records — never the token's — so the organization the token
    /// names is neither read nor written, and what the caller creates is its recorded organization's.
    /// </summary>
    [Fact]
    public async Task ATokenNamingAnotherOrganizationThanTheIdentityRecord_NeitherReadsNorWritesThere()
    {
        await using var host = await StartAsync();
        using var owner = host.ClientFor("owner-admin");
        using var claimant = host.ClientFor("claimed-elsewhere-admin");
        var target = await OrderWithAPoleAsync(owner, "caller-org-7");
        (await StageAsync(owner, "caller-org-7", target)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await TenantOfAsync(claimant)).Should().Be(TestIdentities.OtherOrganization, "the token's organization claim is not the data scope");
        await (await ChangeSetsAsync(claimant, "caller-org-7")).ShouldBeProblemAsync(HttpStatusCode.NotFound, WorkflowProblemCodes.OrderNotFound);
        await (await StageAsync(claimant, "caller-org-7", target)).ShouldBeProblemAsync(HttpStatusCode.NotFound, WorkflowProblemCodes.OrderNotFound);
        (await claimant.GetOrderAsync("caller-org-7")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await claimant.CreateOrderAsync("caller-org-8")).StatusCode.Should().Be(HttpStatusCode.Created);

        (await CountAsync(host, """SELECT "OrganizationId"::text AS "Value" FROM "ServiceOrders" WHERE "Id" = 'caller-org-8'"""))
            .Should().Be(TestIdentities.OtherOrganization.ToString());
        (await CountAsync(host, """SELECT count(*)::text AS "Value" FROM neutral_operator."ServiceOrderOccupancyChangeSets" """)).Should().Be("1", "only the owner's own staging");
    }

    /// <summary>
    /// A service principal has no identity record: the chassis leaves it unresolved and asks the kernel nothing, so its data
    /// scope is the organization host code enters for the unit of work — none here — whatever organization its token names
    /// (XD01-561 reads no token claim), never one the kernel would answer.
    /// </summary>
    [Theory]
    [InlineData("service-caller")]
    [InlineData("service-caller-owner")]
    public async Task AServiceCaller_IsLeftUnresolved_WithoutAskingTheKernelWhoItIs(string token)
    {
        await using var host = await StartAsync();
        using var caller = host.ClientFor(token);

        var tenant = await TenantOfAsync(caller);

        tenant.Should().Be(Guid.Empty, "a service principal has no membership, and the kernel would name another organization");
        IdentityCallsWith(host, token).Should().Be(0);
    }

    /// <summary>
    /// The answers a service caller gets from this host's routes with and without the caller's organization resolution
    /// (verified against the host without <c>UseKernelCallerOrganization</c>): its rights on an order are its
    /// <c>WorkflowPrincipal</c>'s, which the resolution leaves alone, whatever organization its token names.
    /// </summary>
    [Theory]
    [InlineData("service-caller")]
    [InlineData("service-caller-owner")]
    public async Task AServiceCaller_ReadsAndWritesAnOrganizationsOrder_AsWithoutTheResolution(string token)
    {
        await using var host = await StartAsync();
        using var owner = host.ClientFor("owner-admin");
        using var caller = host.ClientFor(token);
        var target = await OrderWithAPoleAsync(owner, "caller-org-5");

        var read = await caller.GetOrderAsync("caller-org-5");
        var changeSets = await ChangeSetsAsync(caller, "caller-org-5");
        var staged = await StageAsync(caller, "caller-org-5", target);
        var created = await caller.CreateOrderAsync("caller-org-6");

        read.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await changeSets.ShouldBeProblemAsync(HttpStatusCode.NotFound, WorkflowProblemCodes.OrderNotFound);
        await staged.ShouldBeProblemAsync(HttpStatusCode.NotFound, WorkflowProblemCodes.OrderNotFound);
        created.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CountAsync(host, """SELECT count(*)::text AS "Value" FROM "ServiceOrders" """)).Should().Be("1", "the service caller wrote nothing");
        (await CountAsync(host, """SELECT count(*)::text AS "Value" FROM neutral_operator."ServiceOrderOccupancyChangeSets" """)).Should().Be("0");
    }

    /// <summary>
    /// Answers <see cref="Path"/> — behind the host's whole pipeline (authentication, authorization and
    /// <c>UseKernelCallerOrganization</c>), as an endpoint the host does not map — with the request's
    /// <see cref="ITenantContext.CurrentOrganizationId"/>, the organization its reads and writes are stamped with.
    /// </summary>
    private sealed class TenantProbe : IStartupFilter
    {
        public const string Path = "/test/tenant";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Map(Path, branch => branch.Run(context => context.Response.WriteAsync(
                context.RequestServices.GetRequiredService<ITenantContext>().CurrentOrganizationId.ToString("D"))));
        };
    }
}
