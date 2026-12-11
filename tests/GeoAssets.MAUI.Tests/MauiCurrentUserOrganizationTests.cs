using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using FluentAssertions;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.MAUI.Services.Identity;
using Microsoft.AspNetCore.Components.Authorization;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-639: a CIAM token carries no organization claim, so MAUI's current user takes the kernel's answer for the caller
/// (<c>GET /api/identity/me</c>, through the app's real <see cref="RestGeoAuthorizationService"/> over an in-process
/// handler), remembers it on the device and uses it offline. A token claim, when there is one, is kept.
/// </summary>
public sealed class MauiCurrentUserOrganizationTests : IDisposable
{
    private const string Technician = "technician-object-id";
    private const string OtherUser = "other-object-id";
    private static readonly Guid Contractor = Guid.Parse("c0c0c0c0-0000-4000-8000-000000000639");
    private static readonly Guid Distributor = Guid.Parse("d0d0d0d0-0000-4000-8000-000000000639");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"xd01-639-{Guid.NewGuid():N}");
    private readonly CallerOrganizationStore _store;

    public MauiCurrentUserOrganizationTests() => _store = new CallerOrganizationStore(_directory);

    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task WithoutAClaim_TheUsersOrganization_IsTheKernels_AndIsRemembered()
    {
        var kernel = new Kernel(Contractor);

        var user = await Accessor(Technician, kernel).GetCurrentUserAsync();

        user!.OrganizationId.Should().Be(Contractor);
        kernel.MeRequests.Should().Be(1);
        (await _store.GetAsync(Technician)).Should().Be(Contractor);
    }

    [Fact]
    public async Task WithoutAClaim_AndTheKernelUnreachable_TheRememberedOrganizationIsUsed()
    {
        await Accessor(Technician, new Kernel(Contractor)).GetCurrentUserAsync();

        var offline = await Accessor(Technician, Kernel.Offline()).GetCurrentUserAsync();

        offline!.OrganizationId.Should().Be(Contractor, "the technician works offline as their own organization");
    }

    [Fact]
    public async Task WithoutAClaim_TheKernelUnreachable_AndNothingRemembered_HasNoOrganization()
    {
        var user = await Accessor(Technician, Kernel.Offline()).GetCurrentUserAsync();

        user!.OrganizationId.Should().Be(Guid.Empty);
    }

    [Fact]
    public async Task AnotherUsersRememberedOrganization_IsNeverTaken()
    {
        await Accessor(OtherUser, new Kernel(Distributor)).GetCurrentUserAsync();

        var user = await Accessor(Technician, Kernel.Offline()).GetCurrentUserAsync();

        user!.OrganizationId.Should().Be(Guid.Empty);
    }

    [Fact]
    public async Task AKernelAnswerOfNoOrganization_ReplacesARememberedOne()
    {
        await Accessor(Technician, new Kernel(Contractor)).GetCurrentUserAsync();

        var user = await Accessor(Technician, new Kernel(null)).GetCurrentUserAsync();

        user!.OrganizationId.Should().Be(Guid.Empty);
        (await _store.GetAsync(Technician)).Should().Be(Guid.Empty);
    }

    [Fact]
    public async Task WithAClaim_TheClaimIsKept_AndTheKernelIsNotAsked()
    {
        var kernel = new Kernel(Distributor);
        var mapping = new ClaimMapping
        {
            ObjectIdClaimTypes = ["oid"],
            OrganizationIdClaimTypes = ["organization_id"],
        };

        var user = await Accessor(Technician, kernel, mapping, new Claim("organization_id", Contractor.ToString())).GetCurrentUserAsync();

        user!.OrganizationId.Should().Be(Contractor);
        kernel.MeRequests.Should().Be(0);
    }

    [Fact]
    public async Task SignedOut_IsNoUser_AndTheKernelIsNotAsked()
    {
        var kernel = new Kernel(Contractor);
        var accessor = new MauiCurrentUserAccessor(
            new FixedAuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())), Identity(kernel), _store);

        (await accessor.GetCurrentUserAsync()).Should().BeNull();
        kernel.MeRequests.Should().Be(0);
    }

    [Fact]
    public async Task AFailedLookup_IsNotKept_SoTheNextCallReachesTheKernel()
    {
        var kernel = new Kernel(Contractor) { Reachable = false };
        var accessor = Accessor(Technician, kernel);

        (await accessor.GetCurrentUserAsync())!.OrganizationId.Should().Be(Guid.Empty);
        kernel.Reachable = true;
        var online = await accessor.GetCurrentUserAsync();

        online!.OrganizationId.Should().Be(Contractor, "the app opened offline picks up the kernel's answer once online");
        kernel.MeRequests.Should().Be(1);
    }

    [Fact]
    public async Task TheStore_SurvivesANewInstance_AndReadsACorruptFileAsEmpty()
    {
        await _store.SetAsync(Technician, Contractor);
        using (var reopened = new CallerOrganizationStore(_directory))
            (await reopened.GetAsync(Technician)).Should().Be(Contractor);

        await File.WriteAllTextAsync(Path.Combine(_directory, "caller-organizations.json"), "not json");
        using var corrupt = new CallerOrganizationStore(_directory);

        (await corrupt.GetAsync(Technician)).Should().BeNull();
        await corrupt.SetAsync(Technician, Distributor);
        (await corrupt.GetAsync(Technician)).Should().Be(Distributor);
    }

    private MauiCurrentUserAccessor Accessor(string objectId, Kernel kernel, ClaimMapping? mapping = null, params Claim[] extra)
    {
        var identity = new ClaimsIdentity([new Claim("oid", objectId), new Claim("name", "Técnico"), .. extra], "MSAL");
        return new MauiCurrentUserAccessor(
            new FixedAuthenticationState(new ClaimsPrincipal(identity)), Identity(kernel), _store, mapping);
    }

    private static RestGeoAuthorizationService Identity(Kernel kernel) =>
        new(new HttpClient(kernel) { BaseAddress = new Uri("https://gateway.test/api/identity/") });

    private sealed class FixedAuthenticationState(ClaimsPrincipal principal) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(principal));
    }

    /// <summary>The kernel's <c>/api/identity</c> routes: <c>me</c> answers <paramref name="organizationId"/>.</summary>
    private sealed class Kernel(Guid? organizationId) : HttpMessageHandler
    {
        public bool Reachable { get; set; } = true;

        public int MeRequests { get; private set; }

        public static Kernel Offline() => new(null) { Reachable = false };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!Reachable)
                throw new HttpRequestException("No route to the gateway (offline).");

            var path = request.RequestUri!.AbsolutePath;
            if (string.Equals(path, "/api/identity/me", StringComparison.Ordinal))
            {
                MeRequests++;
                var me = new AuthorizationContextDto(Guid.NewGuid(), "tech@contractor.test", "Técnico", organizationId, [], [], []);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(me) });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<object>()) });
        }
    }
}
