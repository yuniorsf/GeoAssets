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

    /// <summary>How long a signal is awaited before the test fails instead of hanging; never what decides an outcome.</summary>
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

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
    /// is false — as the token-carrying client does before the sign-in callback completed. <see cref="WhenCalledAsync"/>
    /// signals a given number of calls, which the loader makes on threads of its own; <see cref="HoldNextCall"/> keeps the
    /// next one running until the test answers it.</summary>
    private sealed class FakeOrderTypeRepository : IOrderTypeRepository
    {
        private readonly Lock _sync = new();
        private readonly List<(int Count, TaskCompletionSource Signal)> _waiters = [];
        private int _calls;
        private volatile bool _signedIn;

        public bool SignedIn { get => _signedIn; set => _signedIn = value; }

        private TaskCompletionSource<IReadOnlyList<OrderType>>? _held;

        public int Calls
        {
            get { lock (_sync) return _calls; }
        }

        /// <summary>Makes the next <see cref="GetAllAsync"/> return the returned source's task: it runs until answered.</summary>
        public TaskCompletionSource<IReadOnlyList<OrderType>> HoldNextCall()
        {
            var held = new TaskCompletionSource<IReadOnlyList<OrderType>>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync) _held = held;
            return held;
        }

        /// <summary>Completes once <see cref="GetAllAsync"/> has been called <paramref name="count"/> times.</summary>
        public Task WhenCalledAsync(int count)
        {
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync)
            {
                if (_calls >= count) return Task.CompletedTask;
                _waiters.Add((count, signal));
            }

            return signal.Task.WaitAsync(HangGuard);
        }

        public Task<IReadOnlyList<OrderType>> GetAllAsync(CancellationToken ct = default)
        {
            List<TaskCompletionSource> reached;
            TaskCompletionSource<IReadOnlyList<OrderType>>? held;
            lock (_sync)
            {
                _calls++;
                reached = _waiters.Where(w => w.Count <= _calls).Select(w => w.Signal).ToList();
                _waiters.RemoveAll(w => w.Count <= _calls);
                held = _held;
                _held = null;
            }

            foreach (var signal in reached) signal.SetResult();
            if (held is not null) return held.Task;
            return SignedIn
                ? Task.FromResult<IReadOnlyList<OrderType>>([PoleWorkType()])
                : Task.FromException<IReadOnlyList<OrderType>>(NoToken());
        }

        public static AccessTokenNotAvailableException NoToken() => new(
            new FakeNavigation(),
            new AccessTokenResult(AccessTokenResultStatus.RequiresRedirect, null!, "authentication/login", null),
            ["api://kernel/access_as_user"]);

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
        var loaded = LoadedSignal(sut);
        authentication.SignIn();                // the callback completed
        await WithinGuard(loaded);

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

        var loaded = LoadedSignal(sut);
        sut.LoadOnSignIn(authentication);
        await WithinGuard(loaded);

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
        var loaded = LoadedSignal(sut);
        authentication.SignIn();
        await WithinGuard(loaded);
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
        await repository.WhenCalledAsync(2);    // the change asked for the types
        await sut.LoadAsync();                  // and that load is over (LoadAsync joins a load in progress)
        sut.IsLoaded.Should().BeFalse();

        repository.SignedIn = true;
        var loaded = LoadedSignal(sut);
        authentication.NotifyUnchanged();
        await WithinGuard(loaded);

        registry.Find(PoleWork).Should().NotBeNull();
    }

    [Fact]
    public async Task AChangeWhileATokenlessLoadStillRuns_LoadsAgain_OnceThatOneEnds()
    {
        var registry = Registry();
        var repository = new FakeOrderTypeRepository();
        var authentication = new FakeAuthentication();
        using var sut = Sut(registry, repository);
        await sut.LoadAsync();
        sut.LoadOnSignIn(authentication);
        var tokenless = repository.HoldNextCall();
        authentication.SignIn();                // signed in, but the token is not there yet
        await repository.WhenCalledAsync(2);    // that load asked for the types and is still waiting for its answer

        repository.SignedIn = true;
        var loaded = LoadedSignal(sut);
        authentication.NotifyUnchanged();       // the token is there now: this change joins the load still running
        tokenless.SetException(FakeOrderTypeRepository.NoToken());
        await WithinGuard(loaded);

        registry.Find(PoleWork).Should().NotBeNull();
        repository.Calls.Should().Be(3);
    }

    [Fact]
    public void LoadOnSignIn_NullProvider_Throws()
    {
        using var sut = Sut(Registry(), new FakeOrderTypeRepository());

        var act = () => sut.LoadOnSignIn(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>Set once <paramref name="sut"/> has loaded the server's types — signalled by
    /// <see cref="OrderTypeCatalogLoader.StatusChanged"/>, raised on the loader's own thread, never polled. Take it before
    /// the action that loads them and await it through <see cref="WithinGuard"/>.</summary>
    private static TaskCompletionSource LoadedSignal(OrderTypeCatalogLoader sut)
    {
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sut.StatusChanged += () =>
        {
            if (sut.IsLoaded) loaded.TrySetResult();
        };
        if (sut.IsLoaded) loaded.TrySetResult();
        return loaded;
    }

    /// <summary><paramref name="signal"/>'s task, failing after <see cref="HangGuard"/> instead of hanging.</summary>
    private static Task WithinGuard(TaskCompletionSource signal) => signal.Task.WaitAsync(HangGuard);
}
