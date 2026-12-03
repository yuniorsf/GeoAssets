using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using GeoAssets.Observability.Integration.Tests.Hosts;
using GeoAssets.Testing.Telemetry;
using Xunit;

namespace GeoAssets.Observability.Integration.Tests.Metrics;

/// <summary>
/// XD01-530: <c>geoassets.ipbilling.grant_sync</c> (XD01-395) as the real IP-billing host's meter provider exports it while its
/// own background dispatcher sends the grant changes two município saves queued to a stub kernel: one grant the kernel creates
/// (<c>synced</c>), one it keeps answering 503 — retried once (<c>retry</c>), then given up after
/// <c>GrantSync:MaxAttempts</c> = 2 (<c>failed</c>). Tagged by outcome only.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Observability")]
public sealed class GrantSyncMetricsTests
{
    private const string GrantSync = "geoassets.ipbilling.grant_sync";

    private static readonly Guid Distribuidora = new("d0d0d0d0-0000-4000-8000-000000000530");
    private static readonly Guid ReachablePrefeitura = new("a0a0a0a0-0000-4000-8000-000000000530");
    private static readonly Guid UnreachablePrefeitura = new("b0b0b0b0-0000-4000-8000-000000000530");

    [Fact]
    public async Task TheDispatcher_CountsEachAttemptByOutcome_SyncedRetryAndFailed()
    {
        await using var host = await IpBillingTelemetryHost.StartAsync(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["GrantSync:PollInterval"] = "00:00:00.050",
                ["GrantSync:InitialBackoff"] = "00:00:00.010",
                ["GrantSync:MaxBackoff"] = "00:00:00.020",
                ["GrantSync:MaxAttempts"] = "2",
            },
            kernel => kernel.UnavailableFor[UnreachablePrefeitura] = true);
        using var client = host.ClientFor(IpBillingKernelStub.ManagerToken);

        (await CreateMunicipioAsync(client, "2927408", ReachablePrefeitura)).Should().Be(HttpStatusCode.Created);
        (await CreateMunicipioAsync(client, "2304400", UnreachablePrefeitura)).Should().Be(HttpStatusCode.Created);

        var readings = await UntilAsync(host, r => r.ContainsKey("outcome=synced") && r.ContainsKey("outcome=failed"));

        readings.Should().BeEquivalentTo(new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["outcome=synced"] = 1,
            ["outcome=retry"] = 1,
            ["outcome=failed"] = 1,
        });
        var metric = host.Telemetry.Latest(GrantSync)!;
        metric.Unit.Should().Be("{requests}");
        metric.MeterName.Should().Be("GeoAssets");
        host.Kernel.Upserts.Should().HaveCount(3, "one attempt synced, two failed");
    }

    private static async Task<HttpStatusCode> CreateMunicipioAsync(HttpClient client, string ibgeCode, Guid prefeitura)
    {
        using var response = await client.PostAsJsonAsync(
            new Uri("/api/ip-billing/municipios", UriKind.Relative),
            new { ibgeCode, name = $"Município {ibgeCode}", uf = "BA", distribuidoraOrganizationId = Distribuidora, prefeituraOrganizationId = prefeitura });
        return response.StatusCode;
    }

    /// <summary>The counter's points by tag set once <paramref name="done"/> holds for them (the dispatcher runs on its own schedule), then once more after a settle.</summary>
    private static async Task<IReadOnlyDictionary<string, double>> UntilAsync(IpBillingTelemetryHost host, Func<IReadOnlyDictionary<string, double>, bool> done)
    {
        var deadline = Task.Delay(TimeSpan.FromSeconds(15));
        while (true)
        {
            var readings = Read(host);
            if (done(readings))
            {
                await Task.Delay(300); // nothing more may be counted: the failed request is never retried
                return Read(host);
            }

            if (deadline.IsCompleted)
                throw new TimeoutException($"The dispatcher did not finish in time; counted: {string.Join(", ", readings.Select(r => $"{r.Key}={r.Value}"))}");
            await Task.Delay(50);
        }
    }

    private static Dictionary<string, double> Read(IpBillingTelemetryHost host)
    {
        TelemetryCapture.Flush(host.Services);
        return host.Telemetry.Readings(GrantSync).ToDictionary(r => string.Join(',', r.TagPairs), r => r.Value, StringComparer.Ordinal);
    }
}
