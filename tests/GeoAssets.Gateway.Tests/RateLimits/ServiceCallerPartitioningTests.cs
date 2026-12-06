using System.Net;
using System.Security.Claims;
using FluentAssertions;
using GeoAssets.Identity.Authentication;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace GeoAssets.Gateway.Tests.RateLimits;

/// <summary>
/// XD01-584: a validated token holding the <c>GeoAssets.ServiceCaller</c> app role is a service — keyed by its calling app
/// and limited by the <c>service</c> policy on every path; a decoded-only, failed or role-less token never is.
/// </summary>
public sealed class ServiceCallerPartitioningTests
{
    private const string OrgClaim = "org_id";
    private static readonly IPAddress Client = IPAddress.Parse("203.0.113.9");
    private static readonly ClaimMapping WithOrganization = new() { OrganizationIdClaimTypes = [OrgClaim] };

    private static GatewayTokenValidation Validation(GatewayTokenValidationOutcome outcome, params (string Type, string Value)[] claims) =>
        new(outcome, [.. claims.Select(c => new Claim(c.Type, c.Value))]);

    private static PartitionCaller Resolve(GatewayTokenValidationOutcome outcome, params (string Type, string Value)[] claims) =>
        RateLimitPartitionKeyResolver.Resolve(Validation(outcome, claims), WithOrganization, Client);

    [Fact]
    public void AValidatedServiceToken_IsKeyedByItsAuthorizedParty_AheadOfAnOrganizationOrSubject()
    {
        var caller = Resolve(
            GatewayTokenValidationOutcome.Valid,
            ("roles", GeoAppRoles.ServiceCaller), ("azp", "no-server-app"), ("appid", "v1-app"), ("oid", "sp-object"), (OrgClaim, "acme"));

        caller.Should().Be(new PartitionCaller("app:no-server-app", "app", GatewayTokenValidationOutcome.Valid));
        caller.IsServiceCaller.Should().BeTrue();
    }

    [Fact]
    public void AValidatedServiceToken_WithoutAzp_FallsBackToAppIdThenOidThenSub()
    {
        Resolve(GatewayTokenValidationOutcome.Valid, ("roles", GeoAppRoles.ServiceCaller), ("appid", "v1-app"), ("oid", "sp"), ("sub", "s"))
            .Key.Should().Be("app:v1-app");
        Resolve(GatewayTokenValidationOutcome.Valid, ("roles", GeoAppRoles.ServiceCaller), ("oid", "sp"), ("sub", "s"))
            .Key.Should().Be("app:sp");
        Resolve(GatewayTokenValidationOutcome.Valid, ("roles", GeoAppRoles.ServiceCaller), ("sub", "s"))
            .Key.Should().Be("app:s");
    }

    [Fact]
    public void TheRoleCountsAmongSeveral()
    {
        Resolve(GatewayTokenValidationOutcome.Valid, ("roles", "Reader"), ("roles", GeoAppRoles.ServiceCaller), ("azp", "app"))
            .IsServiceCaller.Should().BeTrue();
    }

    [Fact]
    public void AValidatedServiceToken_NamingNoApp_IsNoService_AndKeysByTheAddress()
    {
        var caller = Resolve(GatewayTokenValidationOutcome.Valid, ("roles", GeoAppRoles.ServiceCaller));

        caller.Should().Be(new PartitionCaller("ip:203.0.113.9", "ip", GatewayTokenValidationOutcome.Valid));
        caller.IsServiceCaller.Should().BeFalse();
    }

    [Fact]
    public void AVeryLongAppId_IsKeyedByItsHash()
    {
        var caller = Resolve(GatewayTokenValidationOutcome.Valid, ("roles", GeoAppRoles.ServiceCaller), ("azp", new string('a', 500)));

        caller.Key.Should().StartWith("app:sha256:").And.HaveLength("app:sha256:".Length + 64);
        caller.IsServiceCaller.Should().BeTrue();
    }

    [Theory]
    [InlineData("Reader")]
    [InlineData("geoassets.servicecaller")]
    [InlineData("GeoAssets.ServiceCaller ")]
    public void AValidatedTokenWithoutTheExactRole_IsAUser(string role)
    {
        var caller = Resolve(GatewayTokenValidationOutcome.Valid, ("roles", role), ("azp", "app"), ("oid", "alice"));

        caller.Should().Be(new PartitionCaller("sub:alice", "sub", GatewayTokenValidationOutcome.Valid));
    }

    [Fact]
    public void TheRoleInAnotherClaim_IsNotTheAppRole()
    {
        Resolve(GatewayTokenValidationOutcome.Valid, ("role", GeoAppRoles.ServiceCaller), ("scp", GeoAppRoles.ServiceCaller), ("oid", "alice"))
            .IsServiceCaller.Should().BeFalse();
    }

    [Fact]
    public void ADecodedOnlyToken_ClaimingTheRole_IsNoService_ButKeysByItsSubjectAsBefore()
    {
        // AzureAdCiam not configured: anybody can write the role into an unsigned token, so it buys no escape from the users' buckets.
        var caller = Resolve(GatewayTokenValidationOutcome.Unvalidated, ("roles", GeoAppRoles.ServiceCaller), ("azp", "app"), ("oid", "sp"));

        caller.Should().Be(new PartitionCaller("sub:sp", "sub", GatewayTokenValidationOutcome.Unvalidated));
        caller.IsServiceCaller.Should().BeFalse();
    }

    [Theory]
    [InlineData("Invalid")]
    [InlineData("Unavailable")]
    [InlineData("Absent")]
    public void AnUnusableToken_ClaimingTheRole_KeysByTheAddress(string outcomeName)
    {
        var outcome = Enum.Parse<GatewayTokenValidationOutcome>(outcomeName);

        var caller = Resolve(outcome, ("roles", GeoAppRoles.ServiceCaller), ("azp", "app"));

        caller.Should().Be(new PartitionCaller("ip:203.0.113.9", "ip", outcome));
        caller.IsServiceCaller.Should().BeFalse();
    }

    [Theory]
    [InlineData("/api/geoassets/target-ledger/reserve")]
    [InlineData("/api/v/neutral-operator/workflow/service-orders")]
    [InlineData("/tiles/style.json")]
    [InlineData("/silos/coelba.local/tiles/style.json")]
    [InlineData("/wms")]
    public void Of_AServiceCaller_IsTheServicePolicy_OnEveryPath(string path)
    {
        var service = new PartitionCaller("app:a", PartitionCaller.ServiceSource, GatewayTokenValidationOutcome.Valid);

        GatewayRateLimitPolicies.Of(new PathString(path), service).Should().Be(GatewayRateLimitPolicy.Service);
    }

    [Theory]
    [InlineData("/api/geoassets/widgets", "Api")]
    [InlineData("/wms", "Tiles")]
    public void Of_AnyOtherCaller_IsThePathsPolicy(string path, string expectedName)
    {
        var expected = Enum.Parse<GatewayRateLimitPolicy>(expectedName);
        var user = new PartitionCaller("sub:alice", "sub", GatewayTokenValidationOutcome.Valid);

        GatewayRateLimitPolicies.Of(new PathString(path), user).Should().Be(expected);
        GatewayRateLimitPolicies.Of(new PathString(path), caller: null).Should().Be(expected);
    }

    [Fact]
    public void TheServicePolicy_IsNamedService()
    {
        GatewayRateLimitPolicy.Service.ToName().Should().Be("service");
    }
}
