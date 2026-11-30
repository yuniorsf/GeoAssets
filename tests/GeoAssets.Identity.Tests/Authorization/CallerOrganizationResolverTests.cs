using FluentAssertions;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using Xunit;

namespace GeoAssets.Identity.Tests.Authorization;

/// <summary>
/// XD01-492 — <see cref="CallerOrganizationResolver"/> answers the request's <see cref="AuthorizationContext.Organization"/>,
/// resolved once by the authorization service, with the caller's cancellation token.
/// </summary>
public sealed class CallerOrganizationResolverTests
{
    private static readonly Guid HomeOrg = new("11111111-1111-1111-1111-111111111492");

    private sealed class FakeAuthorizationService(Func<AuthorizationContext> resolve) : IGeoAuthorizationService
    {
        public int Calls { get; private set; }
        public CancellationToken LastToken { get; private set; }

        public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default)
        {
            Calls++;
            LastToken = ct;
            return Task.FromResult(resolve());
        }
    }

    private static AppUser User(Guid? organizationId) => new()
    {
        ExternalObjectId = "user-492",
        Email = "a@example.com",
        DisplayName = "Ada",
        CreatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
        OrganizationId = organizationId,
    };

    [Fact]
    public async Task ResolveAsync_AnswersTheContextsOrganization_WithTheCallersToken()
    {
        var resolved = new CallerOrganization(HomeOrg, CallerOrganizationSource.Token);
        var authorization = new FakeAuthorizationService(() => new AuthorizationContext
        {
            User = User(null), Roles = [], Claims = [], Permissions = [], Organization = resolved,
        });
        using var cts = new CancellationTokenSource();

        var organization = await new CallerOrganizationResolver(authorization).ResolveAsync(cts.Token);

        organization.Should().BeSameAs(resolved);
        authorization.Calls.Should().Be(1);
        authorization.LastToken.Should().Be(cts.Token);
    }

    [Fact]
    public async Task ResolveAsync_Mismatch_IsAnsweredAsIs()
    {
        var authorization = new FakeAuthorizationService(() => new AuthorizationContext
        {
            User = User(HomeOrg), Roles = [], Claims = [], Permissions = [],
            Organization = new CallerOrganization(null, CallerOrganizationSource.Mismatch),
        });

        var organization = await new CallerOrganizationResolver(authorization).ResolveAsync();

        organization.Source.Should().Be(CallerOrganizationSource.Mismatch);
        organization.OrganizationId.Should().BeNull();
    }

    [Fact]
    public async Task ResolveAsync_ContextWithoutAnOrganization_AnswersTheUsersMembership()
    {
        var authorization = new FakeAuthorizationService(() => new AuthorizationContext
        {
            User = User(HomeOrg), Roles = [], Claims = [], Permissions = [],
        });

        var organization = await new CallerOrganizationResolver(authorization).ResolveAsync();

        organization.Should().Be(new CallerOrganization(HomeOrg, CallerOrganizationSource.Membership));
    }

    [Fact]
    public Task ResolveAsync_NoAuthenticatedCaller_PropagatesTheAuthorizationServicesRefusal()
    {
        var authorization = new FakeAuthorizationService(() => throw new UnauthorizedAccessException("No authenticated user."));

        var act = () => new CallerOrganizationResolver(authorization).ResolveAsync();

        return act.Should().ThrowAsync<UnauthorizedAccessException>();
    }
}
