using System.Net;
using FluentAssertions;
using GeoAssets.Testing.Oidc;
using Xunit;

namespace GeoAssets.Server.Tests.Oidc;

/// <summary>
/// XD01-544: <c>AzureAdCiam:LastKnownGoodLifetime</c> on the kernel and on the vertical hosts' own bearer validation, against
/// a local OpenID Connect provider (<see cref="OidcTestServer"/>). IdentityModel keeps a configuration that validated a token
/// as a last-known-good one for that lifetime after it was last the current one, so a key retired from the JWKS still
/// validates until then and is refused after it. IdentityModel times that lifetime with the wall clock (no public clock
/// seam), so these tests configure a lifetime of a few seconds instead of waiting the 5-minute default; the default itself
/// is proved on the configuration manager each host builds (<c>LastKnownGoodLifetimeWiringTests</c>).
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Gateway")]
public sealed class LastKnownGoodLifetimeTests : IDisposable
{
    private static readonly TimeSpan ShortLifetime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(10);

    private readonly OidcTestServer _idp = OidcTestServer.Start();

    public void Dispose() => _idp.Dispose();

    public static TheoryData<string> VerticalHosts => new() { nameof(BearerHost.NeutralOperator), nameof(BearerHost.IpBilling) };

    public static TheoryData<string> AllHosts => new() { nameof(BearerHost.Kernel), nameof(BearerHost.NeutralOperator), nameof(BearerHost.IpBilling) };

    [Theory]
    [MemberData(nameof(VerticalHosts))]
    public async Task AVerticalHost_HonoursARetiredKeysTokens_OnlyForItsLastKnownGoodLifetime(string hostName)
    {
        var bearerHost = BearerHosts.Parse(hostName);
        using var host = await BearerHosts.StartAsync(_idp, bearerHost, ShortLifetime);
        var oldKey = _idp.ActiveKey;
        var oldKeyToken = BearerHosts.TokenFor(_idp, bearerHost).SignedBy(oldKey).Build();
        var lastValidatedWithOldKeys = TimeProvider.System.GetUtcNow();
        (await BearerHosts.StatusAsync(host, oldKeyToken)).Should().Be(HttpStatusCode.OK);

        var newKey = _idp.RotateKey();
        _idp.RetireKey(oldKey.KeyId);
        (await BearerHosts.FirstAsync(host, BearerHosts.TokenFor(_idp, bearerHost).SignedBy(newKey).Build(), HttpStatusCode.OK, Slack))
            .Should().NotBeNull("an unknown kid makes the host re-read the JWKS, which has only the new key");

        (TimeProvider.System.GetUtcNow() - lastValidatedWithOldKeys).Should().BeLessThan(ShortLifetime, "the check below runs inside the window");
        (await BearerHosts.StatusAsync(host, oldKeyToken)).Should().Be(HttpStatusCode.OK, "inside the window the old configuration is a last-known-good one");

        var refusedAt = await BearerHosts.FirstAsync(host, oldKeyToken, HttpStatusCode.Unauthorized, ShortLifetime + Slack);
        refusedAt.Should().NotBeNull("past the configured lifetime the retired key is refused");
        (refusedAt!.Value - lastValidatedWithOldKeys).Should().BeGreaterThanOrEqualTo(ShortLifetime, "not before the lifetime ran out");
        (await BearerHosts.StatusAsync(host, BearerHosts.TokenFor(_idp, bearerHost).SignedBy(newKey).Build())).Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// A metadata outage shorter than the window: the host's attempt to re-read the metadata (an unknown kid asks for it)
    /// gets 503, and the keys it last read keep validating — IdentityModel keeps the current configuration when a refresh
    /// fails, so the shorter lifetime takes nothing away from that resilience.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllHosts))]
    public async Task DuringABriefMetadataOutage_TheHostKeepsValidatingWithTheLastGoodKeys(string hostName)
    {
        var bearerHost = BearerHosts.Parse(hostName);
        using var host = await BearerHosts.StartAsync(_idp, bearerHost);
        var token = BearerHosts.TokenFor(_idp, bearerHost).Build();
        (await BearerHosts.StatusAsync(host, token)).Should().Be(HttpStatusCode.OK);

        _idp.Available = false;
        var fetchesBefore = _idp.MetadataRequests;
        var unpublishedKey = _idp.RotateKey();
        (await BearerHosts.StatusAsync(host, BearerHosts.TokenFor(_idp, bearerHost).SignedBy(unpublishedKey).Build()))
            .Should().Be(HttpStatusCode.Unauthorized, "the provider is unreachable, so the new key cannot be read");
        (await EventuallyAsync(() => _idp.MetadataRequests > fetchesBefore)).Should().BeTrue("the host tried to re-read the metadata during the outage");

        (await BearerHosts.StatusAsync(host, token)).Should().Be(HttpStatusCode.OK, "the keys the host last read still validate");
        (await BearerHosts.StatusAsync(host, BearerHosts.TokenFor(_idp, bearerHost).SignedByForeignKey().Build()))
            .Should().Be(HttpStatusCode.Unauthorized, "a key no configuration ever had is refused");

        _idp.Available = true;
        (await BearerHosts.StatusAsync(host, token)).Should().Be(HttpStatusCode.OK, "after the outage too");
    }

    private static async Task<bool> EventuallyAsync(Func<bool> condition)
    {
        var deadline = TimeProvider.System.GetUtcNow() + Slack;
        while (!condition())
        {
            if (TimeProvider.System.GetUtcNow() >= deadline) return false;
            await Task.Delay(TimeSpan.FromMilliseconds(50), TimeProvider.System);
        }

        return true;
    }
}
