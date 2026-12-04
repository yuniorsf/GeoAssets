using System.Security.Claims;
using FluentAssertions;
using GeoAssets.Web.Services;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Targets;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Web.Tests.Services;

/// <summary>
/// XD01-516 — <see cref="OrderTypeCatalogLoader"/>: the startup load keeps the built-in defaults without a token, and the
/// server's order types (the shared-use pole work type among them, with its target policy) are loaded as soon as the user
/// is signed in — at once when already, else on the next authenticated state change — and only once.
/// </summary>
public sealed class OrderTypeCatalogLoaderTests
{
    private const string PoleWork = "shared-use-pole-work";

    private static OrderType PoleWorkType() => new()
    {
        Id = PoleWork,
        DisplayName = "Shared-use pole work",
        TargetPolicy = new OrderTargetPolicy { TargetAssetTypeIds = ["pole"] },
    };

    private sealed class FakeNavigation : NavigationManager
    {
        public FakeNavigation() => Initialize("https://app.test/", "https://app.test/authentication/login-callback");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    /// <summary>Answers <see cref="GetAllAsync"/> with the pole-work type, or without a token while <see cref="SignedIn"/>
    /// is false — as the token-carrying client does before the sign-in callback completed.</summary>
    private sealed class FakeOrderTypeRepository : IOrderTypeRepository
    {
        public bool SignedIn { get; set; }
        public int Calls { get; private set; }

        public Task<IReadOnlyList<OrderType>> GetAllAsync(CancellationToken ct = default)
        {
            Calls++;
            return SignedIn
                ? Task.FromResult<IReadOnlyList<OrderType>>([PoleWorkType()])
                : Task.FromException<IReadOnlyList<OrderType>>(new AccessTokenNotAvailableException(
                    new FakeNavigation(),
                    new AccessTokenResult(AccessTokenResultStatus.RequiresRedirect, null!, "authentication/login", null),
                    ["api://kernel/access_as_user"]));
        }

        public Task<OrderType?> GetByIdAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(OrderType orderType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(OrderType orderType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeAuthentication : AuthenticationStateProvider
    {
        private ClaimsPrincipal _user = new(new ClaimsIdentity());

        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(_user));

        /// <summary>What the MSAL provider does once the sign-in callback completed.</summary>
        public void SignIn()
        {
            _user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("name", "tester")], "msal"));
            NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
        }

        public void NotifyUnchanged() => NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
    }

    private static OrderTypeRegistry Registry()
    {
        var services = new ServiceCollection().AddOrderTypeRegistry();
        return services.BuildServiceProvider().GetRequiredService<OrderTypeRegistry>();
    }

    private static OrderTypeCatalogLoader Sut(OrderTypeRegistry registry, FakeOrderTypeRepository repository) =>
        new(registry, repository, TimeProvider.System, NullLogger<OrderTypeCatalogLoader>.Instance);

    [Fact]
    public async Task Startup_Signedin_LoadsTheServersTypes_OverTheDefaults()
    {
        var registry = Registry();
        var repository = new FakeOrderTypeRepository { SignedIn = true };
        using var sut = Sut(registry, repository);

        await sut.LoadAsync();

        sut.IsLoaded.Should().BeTrue();
        registry.Find(PoleWork).Should().NotBeNull();
        registry.Find("inspection").Should().NotBeNull("the built-in defaults stay");
    }

    [Fact]
    public async Task Startup_WithoutAToken_KeepsTheDefaults_WithoutThrowing()
    {
        var registry = Registry();
        using var sut = Sut(registry, new FakeOrderTypeRepository());

        await sut.LoadAsync();

        sut.IsLoaded.Should().BeFalse();
        registry.Find(PoleWork).Should().BeNull();
        registry.All.Select(t => t.Id).Should().Contain(["inspection", "maintenance", "emergency-repair"]);
    }

    [Fact]
    public async Task SessionStartingFromSignIn_LoadsTheServersTypes_OnceTheUserIsSignedIn()
    {
        var registry = Registry();
        var repository = new FakeOrderTypeRepository();
        var authentication = new FakeAuthentication();
        using var sut = Sut(registry, repository);
        await sut.LoadAsync();                  // Program.cs, on the sign-in callback: no token yet

        sut.LoadOnSignIn(authentication);       // App: not signed in yet either
        await Task.Yield();
        registry.Find(PoleWork).Should().BeNull();

        repository.SignedIn = true;
        authentication.SignIn();                // the callback completed
        await WaitForAsync(() => sut.IsLoaded);

        registry.Find(PoleWork)!.TargetPolicy.Should().NotBeNull();
    }

    [Fact]
    public async Task AlreadySignedInWhenTheRootComponentStarts_LoadsAtOnce()
    {
        var registry = Registry();
        var repository = new FakeOrderTypeRepository();
        var authentication = new FakeAuthentication();
        using var sut = Sut(registry, repository);
        await sut.LoadAsync();
        repository.SignedIn = true;
        authentication.SignIn();

        sut.LoadOnSignIn(authentication);
        await WaitForAsync(() => sut.IsLoaded);

        registry.Find(PoleWork).Should().NotBeNull();
    }

    [Fact]
    public async Task OnceLoaded_LaterStateChanges_DoNotLoadAgain()
    {
        var registry = Registry();
        var repository = new FakeOrderTypeRepository();
        var authentication = new FakeAuthentication();
        using var sut = Sut(registry, repository);
        await sut.LoadAsync();
        sut.LoadOnSignIn(authentication);
        repository.SignedIn = true;
        authentication.SignIn();
        await WaitForAsync(() => sut.IsLoaded);
        var calls = repository.Calls;

        authentication.NotifyUnchanged();
        sut.LoadOnSignIn(authentication);
        await Task.Yield();

        repository.Calls.Should().Be(calls);
    }

    [Fact]
    public async Task LoadedAtStartup_LoadOnSignIn_DoesNothing()
    {
        var registry = Registry();
        var repository = new FakeOrderTypeRepository { SignedIn = true };
        using var sut = Sut(registry, repository);
        await sut.LoadAsync();

        sut.LoadOnSignIn(new FakeAuthentication());
        await Task.Yield();

        repository.Calls.Should().Be(1);
    }

    [Fact]
    public async Task ATokenStillMissingAfterAChange_KeepsWaiting_ForTheNextOne()
    {
        var registry = Registry();
        var repository = new FakeOrderTypeRepository();
        var authentication = new FakeAuthentication();
        using var sut = Sut(registry, repository);
        await sut.LoadAsync();
        sut.LoadOnSignIn(authentication);

        authentication.SignIn();                // signed in, but the token is not there yet
        await WaitForAsync(() => repository.Calls >= 2);
        sut.IsLoaded.Should().BeFalse();

        repository.SignedIn = true;
        authentication.NotifyUnchanged();
        await WaitForAsync(() => sut.IsLoaded);

        registry.Find(PoleWork).Should().NotBeNull();
    }

    [Fact]
    public void LoadOnSignIn_NullProvider_Throws()
    {
        using var sut = Sut(Registry(), new FakeOrderTypeRepository());

        var act = () => sut.LoadOnSignIn(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>Yields until <paramref name="condition"/> holds; fails after 10,000 yields instead of hanging.</summary>
    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++)
        {
            if (i == 10_000) throw new Xunit.Sdk.XunitException("The condition never held.");
            await Task.Yield();
        }
    }
}
