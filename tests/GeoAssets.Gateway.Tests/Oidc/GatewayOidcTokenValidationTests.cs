using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using FluentAssertions;
using GeoAssets.Testing.Oidc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static GeoAssets.Gateway.Tests.RateLimits.RateLimitTestGateway;

namespace GeoAssets.Gateway.Tests.Oidc;

/// <summary>
/// XD01-526: the gateway's real <c>Program</c> validating bearer tokens (<see cref="GatewayTokenValidator"/>, XD01-398) against a
/// local OpenID Connect provider (<see cref="OidcTestServer"/>, WireMock.Net on a loopback port) it reaches over HTTP — pointed
/// at it through <c>AzureAdCiam:Instance</c>/<c>TenantId</c> only, with no handler or validator replaced. A rate-limit bucket is
/// keyed by a token's organization or subject only when its RS256 signature, issuer and lifetime validate against the
/// provider's JWKS; any other token keys by the client address, and nothing is ever rejected for its token. The signing key
/// rotates: the gateway re-reads the JWKS for an unknown <c>kid</c> and from then on trusts the new key and no retired one.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Gateway")]
public sealed class GatewayOidcTokenValidationTests : IAsyncLifetime, IDisposable
{
    private const string OrganizationClaimSetting = "RateLimiting:OrganizationIdClaimType";

    private readonly OidcTestServer _idp = OidcTestServer.Start();
    private RecordingBackend _backend = null!;

    public async Task InitializeAsync() => _backend = await RecordingBackend.StartAsync("backend");

    public async Task DisposeAsync() => await _backend.DisposeAsync();

    public void Dispose() => _idp.Dispose();

    private GatewayFactory Gateway(params (string Key, string Value)[] more) =>
        Create(_backend, [.. _idp.CiamSettings(clientId: null).Select(s => (s.Key, s.Value!)), .. more]);

    private GatewayFactory GatewayKeyingByOrganization(params (string Key, string Value)[] more) =>
        Gateway([(OrganizationClaimSetting, OidcClaimTypes.OrganizationId), .. more]);

    // ── a validly signed token keys by what it says ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task APersonasValidToken_KeysByItsOrganization_AcrossClientAddresses()
    {
        await using var factory = GatewayKeyingByOrganization(Bucket("Api", 2));
        using var client = factory.CreateClient();
        using var partitions = new PartitionRecorder(factory.Services);
        var token = _idp.Token(OidcPersonas.CemarOperator).Build();

        var statuses = new List<HttpStatusCode>();
        foreach (var ip in new[] { "198.51.100.1", "198.51.100.2", "198.51.100.3" })
            statuses.AddRange(await BurstAsync(client, ApiPath, 1, token, ip));

        statuses.Should().Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], "the validated organization, not the address, is the key");
        partitions.Outcomes.Should().AllBe("org/valid");
        _idp.MetadataRequests.Should().Be(1);
        _idp.JwksRequests.Should().Be(1);
    }

    [Fact]
    public async Task TwoDistributorsOperators_HaveIndependentBuckets()
    {
        await using var factory = GatewayKeyingByOrganization(Bucket("Api", 1));
        using var client = factory.CreateClient();

        var cemar = await BurstAsync(client, ApiPath, 2, _idp.Token(OidcPersonas.CemarOperator).Build(), "198.51.100.1");
        var coelba = await BurstAsync(client, ApiPath, 1, _idp.Token(OidcPersonas.CoelbaOperator).Build(), "198.51.100.1");

        cemar.Should().Equal(HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
        coelba.Should().Equal(HttpStatusCode.OK);
    }

    [Fact]
    public async Task WithoutAnOrganizationClaimConfigured_AValidToken_KeysByItsSubject()
    {
        await using var factory = Gateway();
        using var client = factory.CreateClient();
        using var partitions = new PartitionRecorder(factory.Services);

        await BurstAsync(client, ApiPath, 1, _idp.Token(OidcPersonas.FieldServiceContractor).Build(), "198.51.100.1");

        partitions.Outcomes.Should().Equal("sub/valid");
    }

    [Theory]
    [InlineData(OidcAudiences.Kernel)]
    [InlineData(OidcAudiences.NeutralOperator)]
    [InlineData(OidcAudiences.FieldService)]
    public async Task ATokenForAnyApiTheGatewayFronts_IsValid_TheAudienceIsTheBackendsToCheck(string audience)
    {
        await using var factory = GatewayKeyingByOrganization();
        using var client = factory.CreateClient();
        using var partitions = new PartitionRecorder(factory.Services);

        await BurstAsync(client, ApiPath, 1, _idp.Token(OidcPersonas.NeutralOperatorReviewer).WithAudience(audience).Build(), "198.51.100.1");

        partitions.Outcomes.Should().Equal("org/valid");
    }

    // ── negative tokens key by the client address and never spend the victim's bucket ────────────────────────────

    public static TheoryData<string> Forgeries => new()
    {
        "expired", "not-yet-valid", "foreign-key", "foreign-key-claiming-the-active-kid", "wrong-issuer", "no-audience",
        "alg-none", "alg-confusion-hs256",
    };

    private string Forged(string kind, OidcPersona victim)
    {
        var token = _idp.Token(victim);
        return kind switch
        {
            "expired" => token.Expired().Build(),
            "not-yet-valid" => token.NotYetValid().Build(),
            "foreign-key" => token.SignedByForeignKey().Build(),
            "foreign-key-claiming-the-active-kid" => token.SignedByForeignKey(claimActiveKeyId: true).Build(),
            "wrong-issuer" => token.WithIssuer("https://evil.example/" + _idp.TenantId + "/v2.0").Build(),
            "no-audience" => token.WithoutAudience().Build(),
            "alg-none" => token.WithoutSignature().Build(),
            "alg-confusion-hs256" => token.HmacSignedWithPublicKey().Build(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    [Theory]
    [MemberData(nameof(Forgeries))]
    public async Task ANegativeTokenNamingTheVictimsOrganization_KeysByTheAttackersAddress_AndLeavesTheVictimsBucketAlone(string forgery)
    {
        await using var factory = GatewayKeyingByOrganization(Bucket("Api", 2));
        using var client = factory.CreateClient();
        using var partitions = new PartitionRecorder(factory.Services);

        var attacker = await BurstAsync(client, ApiPath, 3, Forged(forgery, OidcPersonas.CoelbaOperator), "203.0.113.66");
        var attackerOutcomes = partitions.Outcomes;
        var victim = await BurstAsync(client, ApiPath, 3, _idp.Token(OidcPersonas.CoelbaOperator).Build(), "198.51.100.200");

        attacker.Should().Equal(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
        attackerOutcomes.Should().AllBe("ip/invalid");
        victim.Should().Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], "the victim's own full bucket is intact");
    }

    [Theory]
    [MemberData(nameof(Forgeries))]
    public async Task ANegativeToken_IsNeverRejectedByTheGateway(string forgery)
    {
        await using var factory = Gateway();
        using var client = factory.CreateClient();

        var statuses = await BurstAsync(client, ApiPath, 2, Forged(forgery, OidcPersonas.KernelAdmin), "203.0.113.67");

        statuses.Should().AllBeEquivalentTo(HttpStatusCode.OK);
        _backend.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task AnUnavailableProvider_KeysByTheAddress_AsUnavailable()
    {
        _idp.Available = false;
        await using var factory = GatewayKeyingByOrganization();
        using var client = factory.CreateClient();
        using var partitions = new PartitionRecorder(factory.Services);

        var statuses = await BurstAsync(client, ApiPath, 1, _idp.Token(OidcPersonas.CemarOperator).Build(), "203.0.113.68");

        statuses.Should().Equal(HttpStatusCode.OK);
        partitions.Outcomes.Should().Equal("ip/unavailable");
    }

    // ── key rotation ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AfterAKeyRotation_TheGatewayReReadsTheKeys_AndTrustsTheNewKey_AndTheStillPublishedOldOne()
    {
        await using var factory = GatewayKeyingByOrganization();
        using var client = factory.CreateClient();
        using var partitions = new PartitionRecorder(factory.Services);
        var oldKey = _idp.ActiveKey;
        await BurstAsync(client, ApiPath, 1, _idp.Token(OidcPersonas.CemarOperator).Build(), "198.51.100.1");
        var jwksFetchesBefore = _idp.JwksRequests;

        var newKey = _idp.RotateKey();

        (await EventuallyAsync(client, partitions, _idp.Token(OidcPersonas.CemarOperator).SignedBy(newKey).Build(), "org/valid"))
            .Should().Be("org/valid", "an unknown kid makes the gateway re-read the JWKS, which now has the new key");
        _idp.JwksRequests.Should().BeGreaterThan(jwksFetchesBefore);
        (await OutcomeOfAsync(client, partitions, _idp.Token(OidcPersonas.CemarOperator).SignedBy(oldKey).Build())).Should().Be("org/valid");
    }

    [Fact]
    public async Task AfterTheOldKeyIsRetired_ItsTokens_KeyByTheAddress()
    {
        await using var factory = GatewayKeyingByOrganization();
        using var client = factory.CreateClient();
        using var partitions = new PartitionRecorder(factory.Services);
        var oldKey = _idp.ActiveKey;
        (await OutcomeOfAsync(client, partitions, _idp.Token(OidcPersonas.CemarOperator).Build())).Should().Be("org/valid");

        var newKey = _idp.RotateKey();
        _idp.RetireKey(oldKey.KeyId);
        (await EventuallyAsync(client, partitions, _idp.Token(OidcPersonas.CemarOperator).SignedBy(newKey).Build(), "org/valid")).Should().Be("org/valid");

        (await OutcomeOfAsync(client, partitions, _idp.Token(OidcPersonas.CemarOperator).SignedBy(oldKey).Build()))
            .Should().Be("ip/invalid", "the re-read JWKS no longer has the retired key, and the gateway keeps no older key set");
    }

    private static async Task<string> OutcomeOfAsync(HttpClient client, PartitionRecorder partitions, string token)
    {
        var before = partitions.Outcomes.Count;
        using var response = await GetAsync(client, ApiPath, token, "198.51.100.9");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return partitions.Outcomes.Skip(before).Single();
    }

    /// <summary>
    /// Sends <paramref name="token"/> until its partition is <paramref name="expected"/> (at most 10 s): the gateway asks the
    /// metadata source for a refresh on an unknown kid, which may land after that first request.
    /// </summary>
    private static async Task<string> EventuallyAsync(HttpClient client, PartitionRecorder partitions, string token, string expected)
    {
        var deadline = TimeProvider.System.GetUtcNow() + TimeSpan.FromSeconds(10);
        string outcome;
        do
        {
            outcome = await OutcomeOfAsync(client, partitions, token);
            if (string.Equals(outcome, expected, StringComparison.Ordinal)) return outcome;
            await Task.Delay(TimeSpan.FromMilliseconds(100), TimeProvider.System);
        }
        while (TimeProvider.System.GetUtcNow() < deadline);

        return outcome;
    }

    /// <summary>The <c>source/validation</c> tags of every <c>geoassets.gateway.rate_limit_partition</c> measurement of one gateway, in order.</summary>
    private sealed class PartitionRecorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<string> _outcomes = new();

        public PartitionRecorder(IServiceProvider services)
        {
            var scope = services.GetRequiredService<IMeterFactory>();
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, scope)
                    && string.Equals(instrument.Meter.Name, GatewayTelemetry.MeterName, StringComparison.Ordinal)
                    && string.Equals(instrument.Name, GatewayTelemetry.RateLimitPartitionCounterName, StringComparison.Ordinal))
                    listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                string? source = null, validation = null;
                foreach (var tag in tags)
                {
                    if (string.Equals(tag.Key, "source", StringComparison.Ordinal)) source = tag.Value as string;
                    else if (string.Equals(tag.Key, "validation", StringComparison.Ordinal)) validation = tag.Value as string;
                }

                _outcomes.Enqueue(source + "/" + validation);
            });
            _listener.Start();
        }

        public IReadOnlyList<string> Outcomes => [.. _outcomes];

        public void Dispose() => _listener.Dispose();
    }
}
