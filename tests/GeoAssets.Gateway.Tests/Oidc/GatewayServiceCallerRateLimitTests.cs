using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Testing.Oidc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static GeoAssets.Gateway.Tests.RateLimits.RateLimitTestGateway;

namespace GeoAssets.Gateway.Tests.Oidc;

/// <summary>
/// XD01-584: the gateway's real <c>Program</c>, validating tokens against the local OpenID Connect provider
/// (<see cref="OidcTestServer"/>), gives a trusted internal service — a validly signed token holding the
/// <c>GeoAssets.ServiceCaller</c> app role, like NeutralOperator.Server's calls to a silo's ledger — the <c>service</c> policy:
/// one bucket per calling app on every path, apart from the users' <c>api</c>/<c>tiles</c> buckets both ways. A forged or
/// expired token claiming the role, or one the gateway can only decode, is a user as before.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Gateway")]
public sealed class GatewayServiceCallerRateLimitTests : IAsyncLifetime, IDisposable
{
    private const string OrganizationClaimSetting = "RateLimiting:OrganizationIdClaimType";
    private const string ServiceAppId = "a6000000-0000-4000-8000-000000000526";
    private const string OtherServiceAppId = "a7000000-0000-4000-8000-000000000584";
    private const string ServiceAddress = "10.20.0.5";

    private readonly OidcTestServer _idp = OidcTestServer.Start();
    private RecordingBackend _backend = null!;

    public async Task InitializeAsync() => _backend = await RecordingBackend.StartAsync("backend");

    public async Task DisposeAsync() => await _backend.DisposeAsync();

    public void Dispose() => _idp.Dispose();

    private GatewayFactory Gateway(params (string Key, string Value)[] more) =>
        Create(_backend, [.. _idp.CiamSettings(clientId: null).Select(s => (s.Key, s.Value!)), (OrganizationClaimSetting, OidcClaimTypes.OrganizationId), .. more]);

    /// <summary>The client-credentials token of a vertical host's service principal: the app role, the app as <c>azp</c>, no user.</summary>
    private TestTokenBuilder ServiceToken(string appId = ServiceAppId) =>
        _idp.Token(OidcPersonas.ServiceCaller).WithObjectId(appId).WithSubject(appId).WithClaim(OidcClaimTypes.AuthorizedParty, appId);

    [Fact]
    public async Task AValidatedServiceCaller_IsLimitedByTheServiceBucket_NotByTheApiBucket()
    {
        await using var factory = Gateway([.. Bucket("Api", 2), .. Bucket("Service", 4)]);
        using var client = factory.CreateClient();
        using var partitions = new PartitionRecorder(factory.Services);
        using var rejections = new RateLimitedMeasurements(factory.Services.GetRequiredService<IMeterFactory>());
        var token = ServiceToken().Build();

        var statuses = await BurstAsync(client, ApiPath, 4, token, ServiceAddress);
        using var rejected = await GetAsync(client, ApiPath, token, ServiceAddress);

        statuses.Should().AllBeEquivalentTo(HttpStatusCode.OK, "four calls fit the service bucket, though the api bucket holds two");
        rejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        rejected.Headers.RetryAfter.Should().NotBeNull();
        using (var problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync()))
        {
            problem.RootElement.GetProperty("code").GetString().Should().Be("rate-limit.exceeded");
            problem.RootElement.GetProperty("policy").GetString().Should().Be("service");
        }

        partitions.Outcomes.Should().HaveCount(5).And.AllBe("service/app/valid");
        rejections.Measurements.Should().ContainSingle()
            .Which.Tags.Should().ContainSingle(t => string.Equals(t.Key, "policy", StringComparison.Ordinal)).Which.Value.Should().Be("service");
    }

    [Fact]
    public async Task OneServiceBucket_CoversTheApiAndTheTileRoutes()
    {
        await using var factory = Gateway([.. Bucket("Api", 10), .. Bucket("Tiles", 10), .. Bucket("Service", 3)]);
        using var client = factory.CreateClient();
        var token = ServiceToken().Build();

        var api = await BurstAsync(client, ApiPath, 2, token, ServiceAddress);
        var tiles = await BurstAsync(client, TilesPath, 2, token, ServiceAddress);

        api.Should().AllBeEquivalentTo(HttpStatusCode.OK);
        tiles.Should().Equal(HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task UsersExhaustingTheirBuckets_DoNotThrottleTheServiceCaller()
    {
        await using var factory = Gateway([.. Bucket("Api", 1), .. Bucket("Tiles", 1), .. Bucket("Service", 3)]);
        using var client = factory.CreateClient();
        var operatorToken = _idp.Token(OidcPersonas.CemarOperator).Build();

        // Behind the service's own address: an anonymous caller (the address's buckets) and a distributor's operator (its organization's).
        (await BurstAsync(client, ApiPath, 2, remoteIp: ServiceAddress)).Should().Equal(HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
        (await BurstAsync(client, TilesPath, 2, remoteIp: ServiceAddress)).Should().Equal(HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
        (await BurstAsync(client, ApiPath, 2, operatorToken, ServiceAddress)).Should().Equal(HttpStatusCode.OK, HttpStatusCode.TooManyRequests);

        var service = await BurstAsync(client, ApiPath, 2, ServiceToken().Build(), ServiceAddress);
        var serviceTiles = await BurstAsync(client, TilesPath, 1, ServiceToken().Build(), ServiceAddress);

        service.Should().AllBeEquivalentTo(HttpStatusCode.OK);
        serviceTiles.Should().AllBeEquivalentTo(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TheServiceCallerExhaustingItsBucket_DoesNotThrottleUsers()
    {
        await using var factory = Gateway([.. Bucket("Api", 1), .. Bucket("Tiles", 1), .. Bucket("Service", 1)]);
        using var client = factory.CreateClient();

        (await BurstAsync(client, ApiPath, 2, ServiceToken().Build(), ServiceAddress)).Should().Equal(HttpStatusCode.OK, HttpStatusCode.TooManyRequests);

        (await BurstAsync(client, ApiPath, 1, _idp.Token(OidcPersonas.CemarOperator).Build(), ServiceAddress)).Should().Equal(HttpStatusCode.OK);
        (await BurstAsync(client, ApiPath, 1, remoteIp: ServiceAddress)).Should().Equal(HttpStatusCode.OK);
        (await BurstAsync(client, TilesPath, 1, remoteIp: ServiceAddress)).Should().Equal(HttpStatusCode.OK);
        // The service principal's own subject in a token without the role is a user: its api bucket is untouched too.
        var roleless = _idp.Token(OidcPersonas.ServiceCaller).WithObjectId(ServiceAppId).WithRoles().Build();
        (await BurstAsync(client, ApiPath, 1, roleless, ServiceAddress)).Should().Equal(HttpStatusCode.OK);
    }

    [Fact]
    public async Task EachCallingApp_HasItsOwnServiceBucket_AcrossAddresses()
    {
        await using var factory = Gateway(Bucket("Service", 2));
        using var client = factory.CreateClient();
        var token = ServiceToken().Build();

        var replicas = new List<HttpStatusCode>();
        foreach (var replica in new[] { "10.20.0.5", "10.20.0.6", "10.20.0.7" })
            replicas.AddRange(await BurstAsync(client, ApiPath, 1, token, replica));
        var otherApp = await BurstAsync(client, ApiPath, 2, ServiceToken(OtherServiceAppId).Build(), "10.20.0.5");

        replicas.Should().Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], "every replica of one app shares its bucket");
        otherApp.Should().AllBeEquivalentTo(HttpStatusCode.OK);
    }

    public static TheoryData<string> Forgeries => new() { "expired", "foreign-key", "foreign-key-claiming-the-active-kid", "wrong-issuer", "alg-none" };

    private string Forged(string kind)
    {
        var token = ServiceToken();
        return kind switch
        {
            "expired" => token.Expired().Build(),
            "foreign-key" => token.SignedByForeignKey().Build(),
            "foreign-key-claiming-the-active-kid" => token.SignedByForeignKey(claimActiveKeyId: true).Build(),
            "wrong-issuer" => token.WithIssuer("https://evil.example/" + _idp.TenantId + "/v2.0").Build(),
            "alg-none" => token.WithoutSignature().Build(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    [Theory]
    [MemberData(nameof(Forgeries))]
    public async Task AForgedOrExpiredTokenClaimingTheRole_KeysByTheSendersAddress_InTheApiPolicy(string forgery)
    {
        await using var factory = Gateway([.. Bucket("Api", 2), .. Bucket("Service", 100)]);
        using var client = factory.CreateClient();
        using var partitions = new PartitionRecorder(factory.Services);
        using var rejections = new RateLimitedMeasurements(factory.Services.GetRequiredService<IMeterFactory>());

        var forged = await BurstAsync(client, ApiPath, 3, Forged(forgery), "203.0.113.66");
        var forgedOutcomes = partitions.Outcomes;
        var anonymousSameAddress = await BurstAsync(client, ApiPath, 1, remoteIp: "203.0.113.66");
        var realService = await BurstAsync(client, ApiPath, 3, ServiceToken().Build(), ServiceAddress);

        forged.Should().Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], "the role of a token that fails validation buys nothing");
        forgedOutcomes.Should().AllBe("api/ip/invalid");
        anonymousSameAddress.Should().Equal([HttpStatusCode.TooManyRequests], "the forgeries spent their sender's address bucket");
        realService.Should().AllBeEquivalentTo(HttpStatusCode.OK);
        rejections.Measurements.Select(m => m.Tags.Single(t => string.Equals(t.Key, "policy", StringComparison.Ordinal)).Value).Should().AllBeEquivalentTo("api");
    }

    [Fact]
    public async Task WithoutTokenValidation_ATokenClaimingTheRole_IsAUserKeyedByItsSubject_InTheApiPolicy()
    {
        // AzureAdCiam not configured: the token is decoded only, and a decoded role is anyone's to write.
        await using var factory = Create(_backend, [.. Bucket("Api", 2), .. Bucket("Service", 100)]);
        using var client = factory.CreateClient();
        using var partitions = new PartitionRecorder(factory.Services);

        var statuses = await BurstAsync(client, ApiPath, 3, ServiceToken().Build(), ServiceAddress);

        statuses.Should().Equal(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
        partitions.Outcomes.Should().AllBe("api/sub/unvalidated");
    }

    /// <summary>The <c>policy/source/validation</c> tags of every <c>geoassets.gateway.rate_limit_partition</c> measurement of one gateway, in order.</summary>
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
                string? policy = null, source = null, validation = null;
                foreach (var tag in tags)
                {
                    if (string.Equals(tag.Key, "policy", StringComparison.Ordinal)) policy = tag.Value as string;
                    else if (string.Equals(tag.Key, "source", StringComparison.Ordinal)) source = tag.Value as string;
                    else if (string.Equals(tag.Key, "validation", StringComparison.Ordinal)) validation = tag.Value as string;
                }

                _outcomes.Enqueue(policy + "/" + source + "/" + validation);
            });
            _listener.Start();
        }

        public IReadOnlyList<string> Outcomes => [.. _outcomes];

        public void Dispose() => _listener.Dispose();
    }
}
