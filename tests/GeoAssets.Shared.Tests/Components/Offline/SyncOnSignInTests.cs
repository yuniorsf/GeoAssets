using System.Security.Claims;
using Bunit;
using FluentAssertions;
using GeoAssets.Shared.Components.Offline;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Shared.Tests.Services.Offline;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Offline;

/// <summary>XD01-644: the start-up sync runs once the user is signed in, and once only.</summary>
public sealed class SyncOnSignInTests : BunitContext
{
    private readonly HeldSyncClient _client = new();

    public SyncOnSignInTests()
    {
        Services.AddSingleton<ILocalServiceOrderStore, InMemoryServiceOrderStore>();
        Services.AddSingleton<ILocalActionOutbox, InMemoryActionOutbox>();
        Services.AddSingleton<ILocalSyncCursorStore, InMemorySyncCursorStore>();
        Services.AddSingleton<IFieldServiceSyncClient>(_client);
        Services.AddSingleton(TimeProvider.System);
        Services.AddScoped<MauiSyncGateway>();
        Services.AddSingleton(sp => new OfflineSyncCoordinator(
            sp.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, NullLogger<OfflineSyncCoordinator>.Instance));
    }

    private static Task<AuthenticationState> State(bool signedIn) => Task.FromResult(new AuthenticationState(
        signedIn ? new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", "tech")], "MSAL")) : new ClaimsPrincipal(new ClaimsIdentity())));

    /// <summary>The component under the authentication state, as <c>CascadingAuthenticationState</c> provides it.</summary>
    private IRenderedComponent<CascadingValue<Task<AuthenticationState>>> Render(bool signedIn) =>
        Render<CascadingValue<Task<AuthenticationState>>>(p => p
            .Add(c => c.Value, State(signedIn))
            .AddChildContent<SyncOnSignIn>());

    [Fact]
    public void SignedOut_DoesNotSync()
    {
        Render(signedIn: false);

        _client.Pulls.Should().Be(0);
    }

    [Fact]
    public void SignedIn_SyncsOnce_EvenWhenTheStateSettlesAgain()
    {
        var cut = Render(signedIn: true);
        cut.WaitForAssertion(() => _client.Pulls.Should().Be(1));

        cut.Render(p => p.Add(c => c.Value, State(signedIn: true)));
        Render(signedIn: true);

        cut.WaitForAssertion(() => _client.Pulls.Should().Be(1));
    }

    [Fact]
    public void ASignInAfterStartingSignedOut_Syncs()
    {
        var cut = Render(signedIn: false);
        _client.Pulls.Should().Be(0);

        cut.Render(p => p.Add(c => c.Value, State(signedIn: true)));

        cut.WaitForAssertion(() => _client.Pulls.Should().Be(1));
    }
}
