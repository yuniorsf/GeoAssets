using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Provider.Rest;
using Xunit;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>
/// XD01-529 — confirmed single-feature writes (<see cref="Core.Interfaces.IConfirmedFeatureWriter"/>, XD01-494) of a silo's
/// REST entry over the wire, every fault injected on the write itself: the write is sent once (no retry, a 429's
/// <c>Retry-After</c> not honoured), the outcome is translated (4xx Rejected/Forbidden/NotFound with the body's
/// reason, 5xx and an unreachable or too slow server Failed), the local copy is rolled back to the last version the server
/// confirmed and <c>WriteRejected</c> is raised once. The kernel's entry still writes fire-and-forget: a refused write is
/// neither rolled back nor reported.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Providers")]
public sealed class RestConfirmedWriteWireTests : IAsyncDisposable
{
    private const string Silo = "coelba.local";
    private const string Unreachable = "The server could not be reached.";
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(10);

    private readonly RestWireServer _wire = new();
    private readonly ProviderHost _host = new();

    public RestConfirmedWriteWireTests() =>
        _wire.On(RestWireServer.Get("/features/p1"), WireStubs.Json(RestWireServer.Pole("p1", "Confirmed")));

    public ValueTask DisposeAsync()
    {
        _host.Dispose();
        return _wire.DisposeAsync();
    }

    public static TheoryData<string, FeatureWriteOutcome, int?, string?> UpdateFaults => new()
    {
        { nameof(WireFault.TooManyRequests), FeatureWriteOutcome.Rejected, 429, "Too many requests" },
        { nameof(WireFault.BadGateway), FeatureWriteOutcome.Failed, 502, null },
        { nameof(WireFault.GatewayTimeout), FeatureWriteOutcome.Failed, 504, null },
        { nameof(WireFault.SlowPastTimeout), FeatureWriteOutcome.Failed, null, Unreachable },
        { nameof(WireFault.ConnectionReset), FeatureWriteOutcome.Failed, null, Unreachable },
        { nameof(WireFault.TruncatedResponse), FeatureWriteOutcome.Succeeded, null, null },
        { nameof(WireFault.WrongContentType), FeatureWriteOutcome.Succeeded, null, null },
        { nameof(WireFault.MalformedBody), FeatureWriteOutcome.Succeeded, null, null },
    };

    [Theory]
    [MemberData(nameof(UpdateFaults))]
    public async Task AFaultOnAnUpdate_IsSentOnce_TranslatedAndRolledBackToTheConfirmedVersion(
        string faultName, FeatureWriteOutcome outcome, int? status, string? reason)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        _wire.Inject(fault, RestWireServer.Put("/features/p1"), $"PUT {RestWireServer.ApiPath}/features/p1 ", "{}");
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase, Silo);
        await provider.GetByIdAsync("p1");
        var rejections = RecordRejections(provider);

        var result = await provider.UpdateAsync(RestWireServer.Pole("p1", "Edited"));

        result.Should().Be(new FeatureWriteResult(outcome, status, reason));
        (await WireStubs.CountSentAsync(() => _wire.Sent("PUT", "/features/p1"))).Should().Be(1, "a write is never retried");
        if (outcome == FeatureWriteOutcome.Succeeded)
        {
            provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Edited", "a 2xx confirms the write whatever its body or content type");
            rejections.Should().BeEmpty();
            return;
        }

        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Confirmed");
        rejections.Should().ContainSingle().Which.Should().Match<FeatureWriteRejectedEventArgs>(e =>
            e.FeatureId == "p1" && e.Kind == FeatureWriteKind.Update && e.Result == result);
    }

    [Theory]
    [InlineData(403, """{"reason":"Outside your grant on this silo."}""", FeatureWriteOutcome.Forbidden, "Outside your grant on this silo.")]
    [InlineData(404, "", FeatureWriteOutcome.NotFound, null)]
    [InlineData(409, """{"type":"about:blank","title":"Conflict","detail":"The pole changed meanwhile."}""", FeatureWriteOutcome.Rejected, "The pole changed meanwhile.")]
    [InlineData(500, WireStubs.HtmlErrorPage, FeatureWriteOutcome.Failed, null)]
    public async Task ARefusedUpdate_CarriesTheServersReason_WhenItsBodyHasOne(int status, string body, FeatureWriteOutcome outcome, string? reason)
    {
        _wire.On(RestWireServer.Put("/features/p1"), WireMock.ResponseBuilders.Response.Create().WithStatusCode(status).WithBody(body));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase, Silo);
        await provider.GetByIdAsync("p1");

        var result = await provider.UpdateAsync(RestWireServer.Pole("p1", "Edited"));

        result.Should().Be(new FeatureWriteResult(outcome, status, reason));
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Confirmed");
    }

    [Fact]
    public async Task ARefusedCreate_IsWithdrawn()
    {
        _wire.Inject(WireFault.BadGateway, RestWireServer.Post("/features"), "unused");
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase, Silo);
        var rejections = RecordRejections(provider);

        var result = await provider.AddAsync(RestWireServer.Pole("new", "New pole"));

        result.Outcome.Should().Be(FeatureWriteOutcome.Failed);
        provider.AsSync().GetById("new").Should().BeNull();
        rejections.Should().ContainSingle().Which.Kind.Should().Be(FeatureWriteKind.Add);
        _wire.Received("POST", "/features").Should().ContainSingle()
            .Which.Header("X-Tenant-Domain").Should().Be(Silo);
    }

    [Fact]
    public async Task ADeleteWhoseConnectionIsReset_PutsTheFeatureBack()
    {
        _wire.Inject(WireFault.ConnectionReset, RestWireServer.Delete("/features/p1"), $"DELETE {RestWireServer.ApiPath}/features/p1 ");
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase, Silo);

        var result = await provider.DeleteAsync("p1");

        result.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Failed, null, Unreachable));
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Confirmed", "a tile-only feature is read by id before its delete, so it is restored");
        _wire.Sent("DELETE", "/features/p1").Should().Be(1);
    }

    [Fact]
    public async Task ASilosSynchronousUpdate_RefusedInTheBackground_RaisesWriteRejected_AndRollsBack()
    {
        _wire.Inject(WireFault.GatewayTimeout, RestWireServer.Put("/features/p1"), "unused");
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase, Silo);
        await provider.GetByIdAsync("p1");
        var rejected = new TaskCompletionSource<FeatureWriteRejectedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.WriteRejected += (_, e) => rejected.TrySetResult(e);

        provider.AsSync().Update(RestWireServer.Pole("p1", "Edited"));

        var rejection = await rejected.Task.WaitAsync(EventTimeout);
        rejection.Result.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Failed, 504, null));
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Confirmed");
    }

    /// <summary>The kernel's entry keeps its fire-and-forget writes (XD01-494 left them): the refused PUT is sent, the local
    /// edit stays, nothing is reported.</summary>
    [Fact]
    public async Task TheKernelsSynchronousUpdate_RefusedByTheServer_KeepsTheLocalEdit_AndReportsNothing()
    {
        _wire.Inject(WireFault.BadGateway, RestWireServer.Put("/features/p1"), "unused");
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);
        var rejections = RecordRejections(provider);

        provider.AsSync().Update(RestWireServer.Pole("p1", "Edited"));

        await WaitUntilAsync(() => _wire.Received("PUT", "/features/p1").Count == 1);
        await Task.Delay(200);
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Edited");
        rejections.Should().BeEmpty();
        _wire.Received("PUT", "/features/p1").Should().ContainSingle()
            .Which.Header("X-Tenant-Domain").Should().BeNull();
    }

    private static List<FeatureWriteRejectedEventArgs> RecordRejections(RestAssetProvider provider)
    {
        var rejections = new List<FeatureWriteRejectedEventArgs>();
        provider.WriteRejected += (_, e) => rejections.Add(e);
        return rejections;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (waited.Elapsed > EventTimeout) throw new TimeoutException("The condition did not hold in time.");
            await Task.Delay(25);
        }
    }
}
