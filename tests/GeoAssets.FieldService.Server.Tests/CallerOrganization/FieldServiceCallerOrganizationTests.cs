using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Services;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.FieldService.Server.Tests.CallerOrganization;

/// <summary>
/// XD01-579: the organization <c>GeoAssets.FieldService.Server</c> scopes its stores to — the stamp of every connection and
/// transaction of its <c>ServiceOrderDbContext</c> and <c>FieldServiceDbContext</c>, their organization filters and the
/// chains' row-level security — is the kernel's answer for the caller's token (the chassis' <c>AddKernelTenantContext</c> /
/// <c>UseKernelCallerOrganization</c>, XD01-561), never a token claim. Through the host's real routes — the contractor US
/// ledger (<c>FieldServiceDbContext</c>) and the mobile sync (<c>ServiceOrderDbContext</c>) — and its real database under a
/// role row-level security applies to (<see cref="FieldServiceCallerHost"/>):
/// <list type="bullet">
///   <item>a user whose token names no organization (an Entra CIAM token) reads and writes in its identity record's
///   organization, and nothing of another organization's;</item>
///   <item>a token the kernel refuses as naming another organization than the identity record (<c>403 organization.mismatch</c>,
///   XD01-492) is refused for reads and writes before anything is read or written; a token claim only this host could read
///   never moves the caller to the organization it names (XD01-491);</item>
///   <item>an app-only <c>GeoAssets.ServiceCaller</c> is not resolved and costs no identity call: it keeps the scope it had
///   before — the host's claim mapping reads no organization claim, so none — whatever organization its token names.</item>
/// </list>
/// Every test uses organizations of its own, so the tests share one host and database.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class FieldServiceCallerOrganizationTests : IClassFixture<FieldServiceCallerOrganizationTests.SharedHost>
{
    private const string LedgerRoute = "/api/field-service/contractor-us-ledger";
    private const string SyncRoute = "/api/field-service/sync/service-orders";
    private static readonly DateTime Seeded = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task AUserWhoseTokenNamesNoOrganization_WritesUnderItsMembershipOrganization()
    {
        var host = await SharedHost.GetAsync();
        var x = Guid.NewGuid();
        var token = host.Kernel.Issue(new KernelCaller(Guid.NewGuid(), x));
        using var member = host.ClientFor(token);
        await host.SeedOrderAsync(Order("own-order", x));

        var created = await CreateLedgerEntryAsync(member, "by the member");
        var pushed = await PushAsync(member, await PulledAsync(member, "own-order"), ServiceOrderStatus.Pending);

        created.GetProperty("organizationId").GetGuid().Should().Be(x);
        (await host.ScalarAsync(LedgerOrganizationSql, ("id", created.GetProperty("id").GetGuid()))).Should().Be(x.ToString());
        pushed.GetProperty("success").GetBoolean().Should().BeTrue();
        (await host.ScalarAsync(OrderStatusSql, ("id", "own-order"))).Should().Be(ServiceOrderStatus.Pending);
        host.Kernel.IdentityCallsWith(token).Should().BeGreaterThan(0, "the organization is the kernel's answer for the token");
    }

    [Fact]
    public async Task AUserWhoseTokenNamesNoOrganization_ReadsItsMembershipOrganizationsRows_AndNoneOfAnotherOrganization()
    {
        var host = await SharedHost.GetAsync();
        var (x, y) = (Guid.NewGuid(), Guid.NewGuid());
        using var member = host.ClientFor(host.Kernel.Issue(new KernelCaller(Guid.NewGuid(), x)));
        using var other = host.ClientFor(host.Kernel.Issue(new KernelCaller(Guid.NewGuid(), y)));
        await host.SeedOrderAsync(Order("x-order", x));
        await host.SeedOrderAsync(Order("y-order", y));
        var own = (await CreateLedgerEntryAsync(member, "x entry")).GetProperty("id").GetGuid();
        var foreign = (await CreateLedgerEntryAsync(other, "y entry")).GetProperty("id").GetGuid();

        var ledger = await ReadJsonAsync(await member.GetAsync(new Uri(LedgerRoute, UriKind.Relative)));
        var orders = await PullAsync(member);

        ledger.EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).Should().Equal(own);
        ledger.EnumerateArray().Should().OnlyContain(e => e.GetProperty("organizationId").GetGuid() == x);
        (await member.GetAsync(new Uri($"{LedgerRoute}/{foreign}", UriKind.Relative))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        orders.Select(o => o.Id).Should().Equal("x-order");
        orders.Should().OnlyContain(o => o.OrganizationId == x);
    }

    [Fact]
    public async Task AUserWhoseTokenNamesNoOrganization_ChangesNothingOfAnotherOrganization()
    {
        var host = await SharedHost.GetAsync();
        var (x, y) = (Guid.NewGuid(), Guid.NewGuid());
        using var member = host.ClientFor(host.Kernel.Issue(new KernelCaller(Guid.NewGuid(), x)));
        using var other = host.ClientFor(host.Kernel.Issue(new KernelCaller(Guid.NewGuid(), y)));
        await host.SeedOrderAsync(Order("y-order-2", y));
        var foreign = (await CreateLedgerEntryAsync(other, "y entry")).GetProperty("id").GetGuid();
        var foreignOrder = await PulledAsync(other, "y-order-2");

        var updated = await member.PutAsJsonAsync(new Uri($"{LedgerRoute}/{foreign}", UriKind.Relative), LedgerBody("changed by x"));
        var deleted = await member.DeleteAsync(new Uri($"{LedgerRoute}/{foreign}", UriKind.Relative));
        var pushed = await PushAsync(member, foreignOrder, ServiceOrderStatus.Pending);

        updated.StatusCode.Should().Be(HttpStatusCode.NotFound);
        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, "a delete of an entry the caller cannot see is a no-op");
        (await host.ScalarAsync(LedgerDescriptionSql, ("id", foreign))).Should().Be("y entry");
        pushed.GetProperty("success").GetBoolean().Should().BeFalse();
        pushed.GetProperty("error").GetString().Should().Be("ServiceOrder not found.");
        (await host.ScalarAsync(OrderStatusSql, ("id", "y-order-2"))).Should().Be(ServiceOrderStatus.Draft);
    }

    /// <summary>
    /// A kernel that maps the token's organization claim refuses a token naming another organization than the identity record
    /// (<c>403 organization.mismatch</c>, XD01-492) — so this host refuses the request too, for reads and writes alike, before
    /// anything is read or written. The refusal reaches the caller as the kernel answered it, <c>403 organization.mismatch</c>,
    /// as on NeutralOperator.Server (XD01-583; the chassis' <c>503 kernel.unavailable</c> before).
    /// </summary>
    [Fact]
    public async Task ATokenTheKernelRefusesAsMismatched_IsRefusedForReadsAndWrites_AndNothingIsWritten()
    {
        var host = await SharedHost.GetAsync();
        var (x, y) = (Guid.NewGuid(), Guid.NewGuid());
        using var owner = host.ClientFor(host.Kernel.Issue(new KernelCaller(Guid.NewGuid(), x)));
        using var mismatched = host.ClientFor(host.Kernel.Issue(
            new KernelCaller(Guid.NewGuid(), y) { TokenOrganization = x, KernelRefusesAsMismatched = true }));
        await host.SeedOrderAsync(Order("x-order-3", x));
        var entry = (await CreateLedgerEntryAsync(owner, "x entry")).GetProperty("id").GetGuid();
        var order = await PulledAsync(owner, "x-order-3");
        var before = await CountLedgerAsync(host);

        HttpResponseMessage[] refused =
        [
            await mismatched.GetAsync(new Uri(LedgerRoute, UriKind.Relative)),
            await mismatched.GetAsync(new Uri($"{LedgerRoute}/{entry}", UriKind.Relative)),
            await mismatched.GetAsync(PullUri),
            await mismatched.PostAsJsonAsync(new Uri(LedgerRoute, UriKind.Relative), LedgerBody("by the mismatched token")),
            await mismatched.PutAsJsonAsync(new Uri($"{LedgerRoute}/{entry}", UriKind.Relative), LedgerBody("changed")),
            await mismatched.PostAsJsonAsync(new Uri(SyncRoute, UriKind.Relative), PushBody(order, ServiceOrderStatus.Pending), GeoJsonSerializer.Options),
        ];

        foreach (var response in refused)
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await ReadJsonAsync(response)).GetProperty("code").GetString().Should().Be("organization.mismatch");
        }

        (await CountLedgerAsync(host)).Should().Be(before, "nothing was written");
        (await host.ScalarAsync(LedgerDescriptionSql, ("id", entry))).Should().Be("x entry");
        (await host.ScalarAsync(OrderStatusSql, ("id", "x-order-3"))).Should().Be(ServiceOrderStatus.Draft);
    }

    /// <summary>
    /// A token claim only this host could read cannot move the caller to another organization (XD01-491): the data scope is the
    /// organization the kernel records — never the token's — so the organization the token names is neither read nor written.
    /// </summary>
    [Fact]
    public async Task ATokenNamingAnotherOrganizationThanTheIdentityRecord_NeitherReadsNorWritesThere()
    {
        var host = await SharedHost.GetAsync();
        var (x, y) = (Guid.NewGuid(), Guid.NewGuid());
        using var owner = host.ClientFor(host.Kernel.Issue(new KernelCaller(Guid.NewGuid(), x)));
        using var claimant = host.ClientFor(host.Kernel.Issue(new KernelCaller(Guid.NewGuid(), y) { TokenOrganization = x }));
        await host.SeedOrderAsync(Order("x-order-4", x));
        var entry = (await CreateLedgerEntryAsync(owner, "x entry")).GetProperty("id").GetGuid();
        var order = await PulledAsync(owner, "x-order-4");

        var created = await CreateLedgerEntryAsync(claimant, "by the claimant");
        var ledger = await ReadJsonAsync(await claimant.GetAsync(new Uri(LedgerRoute, UriKind.Relative)));
        var orders = await PullAsync(claimant);
        var updated = await claimant.PutAsJsonAsync(new Uri($"{LedgerRoute}/{entry}", UriKind.Relative), LedgerBody("changed by the claimant"));
        var pushed = await PushAsync(claimant, order, ServiceOrderStatus.Pending);

        created.GetProperty("organizationId").GetGuid().Should().Be(y, "the token's organization claim is not the data scope");
        ledger.EnumerateArray().Should().OnlyContain(e => e.GetProperty("organizationId").GetGuid() == y);
        ledger.EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).Should().NotContain(entry);
        orders.Should().BeEmpty();
        updated.StatusCode.Should().Be(HttpStatusCode.NotFound);
        pushed.GetProperty("success").GetBoolean().Should().BeFalse();
        (await host.ScalarAsync(LedgerDescriptionSql, ("id", entry))).Should().Be("x entry");
        (await host.ScalarAsync(OrderStatusSql, ("id", "x-order-4"))).Should().Be(ServiceOrderStatus.Draft);
    }

    /// <summary>
    /// A service principal has no identity record: the host asks the kernel nothing about it and leaves its organization
    /// unresolved, so it keeps the data scope it had before XD01-579 — the host's claim mapping reads no organization claim,
    /// so none (<see cref="Guid.Empty"/>) — whatever organization its token names: it neither reads nor changes an
    /// organization's rows, and what it writes is stamped with no organization, as before.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AServiceCaller_IsNotResolved_AndKeepsTheScopeItHadBefore(bool tokenNamesTheOrganization)
    {
        var host = await SharedHost.GetAsync();
        var x = Guid.NewGuid();
        using var owner = host.ClientFor(host.Kernel.Issue(new KernelCaller(Guid.NewGuid(), x)));
        var token = host.Kernel.Issue(new KernelCaller(Guid.NewGuid(), x)
        {
            TokenOrganization = tokenNamesTheOrganization ? x : null,
            IsServiceCaller = true,
        });
        using var caller = host.ClientFor(token);
        var orderId = $"x-order-5-{tokenNamesTheOrganization}";
        await host.SeedOrderAsync(Order(orderId, x));
        var entry = (await CreateLedgerEntryAsync(owner, "x entry")).GetProperty("id").GetGuid();
        var order = await PulledAsync(owner, orderId);

        var created = await CreateLedgerEntryAsync(caller, "by the service caller");
        var ledger = await ReadJsonAsync(await caller.GetAsync(new Uri(LedgerRoute, UriKind.Relative)));
        var orders = await PullAsync(caller);
        var updated = await caller.PutAsJsonAsync(new Uri($"{LedgerRoute}/{entry}", UriKind.Relative), LedgerBody("changed by the service caller"));
        var pushed = await PushAsync(caller, order, ServiceOrderStatus.Pending);

        host.Kernel.RequestsWith(token).Should().Be(0, "a service principal has no identity record to ask the kernel for");
        created.GetProperty("organizationId").GetGuid().Should().Be(Guid.Empty);
        ledger.EnumerateArray().Should().OnlyContain(e => e.GetProperty("organizationId").GetGuid() == Guid.Empty);
        orders.Should().NotContain(o => o.OrganizationId == x);
        updated.StatusCode.Should().Be(HttpStatusCode.NotFound);
        pushed.GetProperty("success").GetBoolean().Should().BeFalse();
        (await host.ScalarAsync(LedgerDescriptionSql, ("id", entry))).Should().Be("x entry");
        (await host.ScalarAsync(OrderStatusSql, ("id", orderId))).Should().Be(ServiceOrderStatus.Draft);
    }

    [Fact]
    public async Task ARequestWithoutAToken_IsRefused_WithoutAskingTheKernel()
    {
        var host = await SharedHost.GetAsync();
        using var anonymous = host.ClientFor(null);
        var identityCalls = host.Kernel.IdentityCalls;

        var response = await anonymous.GetAsync(new Uri(LedgerRoute, UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        host.Kernel.IdentityCalls.Should().Be(identityCalls);
    }

    [Fact]
    public async Task AKernelThatCannotAnswer_RefusesTheRequest_AndNothingIsWritten()
    {
        var host = await SharedHost.GetAsync();
        var x = Guid.NewGuid();
        using var member = host.ClientFor(host.Kernel.Issue(new KernelCaller(Guid.NewGuid(), x)));
        var before = await CountLedgerAsync(host);

        HttpResponseMessage response;
        host.Kernel.Unavailable = true;
        try
        {
            response = await member.PostAsJsonAsync(new Uri(LedgerRoute, UriKind.Relative), LedgerBody("during the outage"));
        }
        finally
        {
            host.Kernel.Unavailable = false;
        }

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ReadJsonAsync(response)).GetProperty("code").GetString().Should().Be(KernelFailureTranslation.UnavailableProblemCode);
        (await CountLedgerAsync(host)).Should().Be(before);
    }

    private const string LedgerOrganizationSql = """SELECT "OrganizationId"::text AS "Value" FROM field_service."ContractorUsLedgerEntries" WHERE "Id" = @id""";
    private const string LedgerDescriptionSql = """SELECT "Description" AS "Value" FROM field_service."ContractorUsLedgerEntries" WHERE "Id" = @id""";
    private const string OrderStatusSql = """SELECT "Status" AS "Value" FROM "ServiceOrders" WHERE "Id" = @id""";

    private static readonly Uri PullUri = new($"{SyncRoute}?sinceUtc=2026-01-01T00:00:00Z", UriKind.Relative);

    private static ServiceOrder Order(string id, Guid organization) => new()
    {
        Id = id,
        Title = $"Order {id}",
        OrderTypeId = "type-a",
        CreatedBy = "tester",
        Status = ServiceOrderStatus.Draft,
        OrganizationId = organization,
        CreatedAt = Seeded,
    };

    private static object LedgerBody(string description) => new
    {
        serviceOrderId = (string?)null,
        usCode = "US-1",
        description,
        quantity = 2m,
        unitValue = 10m,
        photoProof = Array.Empty<object>(),
    };

    private static List<PushServiceOrderItem> PushBody(ServiceOrder order, string status)
    {
        order.Status = status;
        return [new PushServiceOrderItem(order, $"idem-{Guid.NewGuid():N}")];
    }

    private static async Task<JsonElement> CreateLedgerEntryAsync(HttpClient client, string description)
    {
        var response = await client.PostAsJsonAsync(new Uri(LedgerRoute, UriKind.Relative), LedgerBody(description));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return await ReadJsonAsync(response);
    }

    private static async Task<List<ServiceOrder>> PullAsync(HttpClient client)
    {
        var response = await client.GetAsync(PullUri);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<List<ServiceOrder>>(GeoJsonSerializer.Options) ?? [];
    }

    private static async Task<ServiceOrder> PulledAsync(HttpClient client, string id) =>
        (await PullAsync(client)).Single(o => string.Equals(o.Id, id, StringComparison.Ordinal));

    private static async Task<JsonElement> PushAsync(HttpClient client, ServiceOrder order, string status)
    {
        var response = await client.PostAsJsonAsync(new Uri(SyncRoute, UriKind.Relative), PushBody(order, status), GeoJsonSerializer.Options);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await ReadJsonAsync(response))[0];
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<int> CountLedgerAsync(FieldServiceCallerHost host) =>
        int.Parse(await host.ScalarAsync("""SELECT count(*)::text AS "Value" FROM field_service."ContractorUsLedgerEntries" """) ?? "0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The class's <see cref="FieldServiceCallerHost"/>, started on first use (<see cref="GetAsync"/>) and shared by its tests,
    /// disposed once the class is done: xUnit disposes this fixture after the class's last test. No test constructor takes it.
    /// </summary>
    private sealed class SharedHost : IAsyncLifetime
    {
        private static readonly SemaphoreSlim Lock = new(1, 1);
        private static FieldServiceCallerHost? _host;

        public static async Task<FieldServiceCallerHost> GetAsync()
        {
            await Lock.WaitAsync();
            try
            {
                return _host ??= await FieldServiceCallerHost.StartAsync();
            }
            finally
            {
                Lock.Release();
            }
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            await Lock.WaitAsync();
            try
            {
                if (_host is not null) await _host.DisposeAsync();
                _host = null;
            }
            finally
            {
                Lock.Release();
            }
        }
    }
}
