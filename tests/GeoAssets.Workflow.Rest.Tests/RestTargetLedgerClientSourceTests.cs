using System.Net;
using FluentAssertions;
using GeoAssets.Core.Providers;
using GeoAssets.Workflow.Targets;
using Xunit;

namespace GeoAssets.Workflow.Rest.Tests;

/// <summary>
/// XD01-520 (ADR-003 D2) — a ledger is its source's: <see cref="RestTargetLedgerClient"/> sends an order on a silo's features to the
/// gateway with the silo's <c>X-Tenant-Domain</c>, and a kernel order to the kernel's root with none, whatever else is configured.
/// </summary>
public sealed class RestTargetLedgerClientSourceTests
{
    private const string Silo = "coelba.local";

    private static readonly Guid Organization = new("dac0be00-5d01-4bab-b499-8a9f000154d2");
    private static readonly TargetLedgerKey Key = new("neutral-operator", "ord-1");

    /// <summary>Reads as a reservation result and as a preview alike.</summary>
    private const string ReserveJson = """
        { "orderTypeId": "shared-use-pole-work", "added": 1, "matched": 1, "eligible": 1, "alreadyInOrder": 0, "truncatedByLimit": 0, "warningCount": 0, "blockedCount": 0,
          "firstPage": { "items": [], "totalCount": 1 } }
        """;

    private static TargetLedgerReserveCommand Command(string? source) => new(
        Key, Organization, "shared-use-pole-work", "identifier-list",
        new Dictionary<string, object>(StringComparer.Ordinal) { ["featureIds"] = new[] { "pole-1" } },
        SourceTenantDomain: source);

    private static RecordingKernelHandler Ledger() => new(request => request.Path switch
    {
        var p when p.EndsWith("/usages", StringComparison.Ordinal) =>
            RecordingKernelHandler.Json(HttpStatusCode.OK, """{ "items": [], "skip": 0, "take": 10, "totalCount": 0 }"""),
        var p when p.EndsWith("/reserve", StringComparison.Ordinal) =>
            RecordingKernelHandler.Json(HttpStatusCode.OK, ReserveJson),
        _ => RecordingKernelHandler.Json(HttpStatusCode.OK, """{ "verticalId": "v", "orderId": "o", "changed": 0, "targets": [] }"""),
    });

    private static RestTargetLedgerClient Sut(RecordingKernelHandler kernel, RecordingKernelHandler? gateway) => new(
        new HttpClient(kernel) { BaseAddress = new Uri("http://kernel.test/") },
        tokenProvider: null,
        gateway is null ? null : new HttpClient(gateway) { BaseAddress = new Uri("http://gateway.test/") });

    private static async Task EveryCallAsync(RestTargetLedgerClient sut, string? source)
    {
        await sut.PreviewAsync(Command(source), CancellationToken.None);
        await sut.ReserveAsync(Command(source), CancellationToken.None);
        await sut.GetUsagesAsync(Key, Organization, source, 0, 10, CancellationToken.None);
        await sut.ReleaseAsync(Key, Organization, source, null, null, CancellationToken.None);
        await sut.CommitAsync(Key, Organization, source, null, null, CancellationToken.None);
    }

    [Fact]
    public async Task EveryCall_ForASiloOrder_GoesToTheGateway_WithTheSilosTenantDomain_AndNeverToTheKernel()
    {
        var kernel = Ledger();
        var gateway = Ledger();

        await EveryCallAsync(Sut(kernel, gateway), Silo);

        kernel.Requests.Should().BeEmpty();
        gateway.Requests.Select(r => r.Path).Should().Equal(
            "/api/targets/ledger/neutral-operator/ord-1/reserve",
            "/api/targets/ledger/neutral-operator/ord-1/reserve",
            "/api/targets/ledger/neutral-operator/ord-1/usages",
            "/api/targets/ledger/neutral-operator/ord-1/release",
            "/api/targets/ledger/neutral-operator/ord-1/commit");
        gateway.Requests.Should().OnlyContain(r => r.Headers.GetValueOrDefault(TenantDomain.Header) == Silo);
        gateway.Requests[2].Query.Should().Contain($"organizationId={Organization:D}", "the organization stays in the query, as for the kernel");
    }

    [Fact]
    public async Task EveryCall_ForAKernelOrder_GoesToTheKernel_WithNoTenantDomain_EvenWithAGatewayConfigured()
    {
        var kernel = Ledger();
        var gateway = Ledger();

        await EveryCallAsync(Sut(kernel, gateway), source: null);

        gateway.Requests.Should().BeEmpty();
        kernel.Requests.Should().HaveCount(5).And.OnlyContain(r => !r.Headers.ContainsKey(TenantDomain.Header));
    }

    [Fact]
    public async Task ASiloOrder_OnAHostWithoutAGateway_IsAConfigurationError_NotAnUnreachableLedger()
    {
        var kernel = Ledger();
        var sut = Sut(kernel, gateway: null);

        var reserve = () => sut.ReserveAsync(Command(Silo), CancellationToken.None);
        var release = () => sut.ReleaseAsync(Key, Organization, Silo, null, null, CancellationToken.None);

        (await reserve.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("GeoCoreServer:GatewayBaseUrl");
        await release.Should().ThrowAsync<InvalidOperationException>();
        kernel.Requests.Should().BeEmpty("a silo's ledger is never asked of the kernel");
    }

    [Theory]
    [InlineData("")]
    [InlineData("coelba.local/api")]
    public async Task ASourceThatIsNotAHostName_IsRefusedBeforeAnyRequest(string source)
    {
        var gateway = Ledger();

        var usages = () => Sut(Ledger(), gateway).GetUsagesAsync(Key, Organization, source, 0, 10, CancellationToken.None);

        await usages.Should().ThrowAsync<ArgumentException>();
        gateway.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ASiloThatIsDownOrUnregistered_IsAnUnavailableLedger_NamedInTheMessage()
    {
        var down = new RecordingKernelHandler(_ => RecordingKernelHandler.Json(HttpStatusCode.BadGateway, "{}"));
        var unregistered = new RecordingKernelHandler(_ => RecordingKernelHandler.Problem(HttpStatusCode.NotFound, WorkflowProblemCodes.OrderTypeNotFound));

        var release = () => Sut(Ledger(), down).ReleaseAsync(Key, Organization, Silo, null, null, CancellationToken.None);
        var reserve = () => Sut(Ledger(), unregistered).ReserveAsync(Command(Silo), CancellationToken.None);

        (await release.Should().ThrowAsync<TargetLedgerUnavailableException>()).Which.Message.Should().Contain($"'{Silo}'");
        (await reserve.Should().ThrowAsync<TargetLedgerUnavailableException>()).Which.Message.Should().Contain($"'{Silo}'").And.Contain("registration is pending");
    }

    [Fact]
    public async Task AnUnreachableSilo_IsAnUnavailableLedger_NamedInTheMessage()
    {
        var unreachable = new RecordingKernelHandler(_ => throw new HttpRequestException("connection refused"));

        var usages = () => Sut(Ledger(), unreachable).GetUsagesAsync(Key, Organization, Silo, 0, 10, CancellationToken.None);

        (await usages.Should().ThrowAsync<TargetLedgerUnavailableException>()).Which.Message.Should().Be($"The target ledger of '{Silo}' is unreachable.");
    }
}
