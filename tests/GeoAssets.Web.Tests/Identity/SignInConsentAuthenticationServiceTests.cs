using System.Text.Json;
using FluentAssertions;
using GeoAssets.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Web.Tests.Identity;

/// <summary>
/// XD01-569: the framework's MSAL interop signs in with <c>DefaultAccessTokenScopes</c> only and never reads
/// <c>AdditionalScopesToConsent</c>, so every sign-in carries the other APIs' scopes as MSAL.js' <c>extraScopesToConsent</c>
/// in its interactive request's additional parameters — what <c>AuthenticationService.js</c> spreads into
/// <c>loginRedirect</c>'s request.
/// </summary>
public sealed class SignInConsentAuthenticationServiceTests
{
    private const string KernelScope = "api://kernel/access_as_user";
    private const string NeutralOperatorScope = "api://neutral-operator/access_as_user";
    private const string IpBillingScope = "api://ipbilling/access_as_user";

    private static readonly JsonSerializerOptions InteropJson = new(JsonSerializerDefaults.Web);

    private sealed class RecordingService : AuthenticationStateProvider, IRemoteAuthenticationService<RemoteAuthenticationState>
    {
        public List<(string Operation, RemoteAuthenticationContext<RemoteAuthenticationState> Context)> Calls { get; } = [];

        public override Task<AuthenticationState> GetAuthenticationStateAsync() => throw new NotSupportedException();

        public Task<RemoteAuthenticationResult<RemoteAuthenticationState>> SignInAsync(RemoteAuthenticationContext<RemoteAuthenticationState> context) =>
            Record("SignIn", context);

        public Task<RemoteAuthenticationResult<RemoteAuthenticationState>> CompleteSignInAsync(RemoteAuthenticationContext<RemoteAuthenticationState> context) =>
            Record("CompleteSignIn", context);

        public Task<RemoteAuthenticationResult<RemoteAuthenticationState>> SignOutAsync(RemoteAuthenticationContext<RemoteAuthenticationState> context) =>
            Record("SignOut", context);

        public Task<RemoteAuthenticationResult<RemoteAuthenticationState>> CompleteSignOutAsync(RemoteAuthenticationContext<RemoteAuthenticationState> context) =>
            Record("CompleteSignOut", context);

        private Task<RemoteAuthenticationResult<RemoteAuthenticationState>> Record(string operation, RemoteAuthenticationContext<RemoteAuthenticationState> context)
        {
            Calls.Add((operation, context));
            return Task.FromResult(new RemoteAuthenticationResult<RemoteAuthenticationState> { Status = RemoteAuthenticationStatus.Redirect });
        }
    }

    private sealed class FakeNavigation : NavigationManager
    {
        public FakeNavigation() => Initialize("http://web/", "http://web/");

        public string? LastHistoryEntryState { get; private set; }

        protected override void NavigateToCore(string uri, NavigationOptions options) => LastHistoryEntryState = options.HistoryEntryState;
    }

    private static RemoteAuthenticationContext<RemoteAuthenticationState> Context(InteractiveRequestOptions? request = null) =>
        new() { State = new RemoteAuthenticationState { ReturnUrl = "http://web/service-orders" }, InteractiveRequest = request };

    private static string[]? ExtraScopes(InteractiveRequestOptions? request) =>
        request is not null && request.TryGetAdditionalParameter<string[]>(SignInConsentAuthenticationService.ExtraScopesToConsentParameter, out var scopes)
            ? scopes
            : null;

    [Fact]
    public async Task ASignInWithoutARequest_GetsASignInRequestNamingTheScopes()
    {
        var inner = new RecordingService();
        var service = new SignInConsentAuthenticationService(inner, [NeutralOperatorScope, IpBillingScope]);

        await service.SignInAsync(Context());

        var request = inner.Calls.Should().ContainSingle().Subject.Context.InteractiveRequest;
        request.Should().NotBeNull();
        request!.Interaction.Should().Be(InteractionType.SignIn);
        request.ReturnUrl.Should().Be("http://web/service-orders");
        ExtraScopes(request).Should().Equal(NeutralOperatorScope, IpBillingScope);
    }

    [Fact]
    public async Task ASignInRequest_KeepsItsOwnParameters_AndGetsTheScopes()
    {
        var inner = new RecordingService();
        var service = new SignInConsentAuthenticationService(inner, [NeutralOperatorScope]);
        var request = new InteractiveRequestOptions { Interaction = InteractionType.SignIn, ReturnUrl = "http://web/" };
        request.TryAddAdditionalParameter("prompt", "login");

        await service.SignInAsync(Context(request));

        ExtraScopes(request).Should().Equal(NeutralOperatorScope);
        request.TryGetAdditionalParameter<string>("prompt", out var prompt).Should().BeTrue();
        prompt.Should().Be("login");
    }

    [Fact]
    public async Task ASignInThatNamesItsOwnExtraScopes_KeepsThem()
    {
        var inner = new RecordingService();
        var service = new SignInConsentAuthenticationService(inner, [NeutralOperatorScope]);
        var request = new InteractiveRequestOptions { Interaction = InteractionType.SignIn, ReturnUrl = "http://web/" };
        request.TryAddAdditionalParameter(SignInConsentAuthenticationService.ExtraScopesToConsentParameter, new[] { IpBillingScope });

        await service.SignInAsync(Context(request));

        ExtraScopes(request).Should().Equal(IpBillingScope);
    }

    [Fact]
    public async Task ATokenRequest_IsPassedOnUnchanged()
    {
        var inner = new RecordingService();
        var service = new SignInConsentAuthenticationService(inner, [NeutralOperatorScope]);
        var request = new InteractiveRequestOptions { Interaction = InteractionType.GetToken, ReturnUrl = "http://web/", Scopes = [NeutralOperatorScope] };

        await service.SignInAsync(Context(request));

        inner.Calls.Should().ContainSingle().Which.Context.InteractiveRequest.Should().BeSameAs(request);
        ExtraScopes(request).Should().BeNull();
    }

    [Fact]
    public async Task WithNoScopes_TheSignInIsPassedOnUnchanged()
    {
        var inner = new RecordingService();
        var service = new SignInConsentAuthenticationService(inner, []);

        await service.SignInAsync(Context());

        inner.Calls.Should().ContainSingle().Which.Context.InteractiveRequest.Should().BeNull();
    }

    [Fact]
    public async Task TheOtherOperations_AreTheInnerServices()
    {
        var inner = new RecordingService();
        var service = new SignInConsentAuthenticationService(inner, [NeutralOperatorScope]);
        var context = Context();

        await service.CompleteSignInAsync(context);
        await service.SignOutAsync(context);
        await service.CompleteSignOutAsync(context);

        inner.Calls.Select(c => c.Operation).Should().Equal("CompleteSignIn", "SignOut", "CompleteSignOut");
        inner.Calls.Should().OnlyContain(c => ReferenceEquals(c.Context, context));
        context.InteractiveRequest.Should().BeNull();
    }

    [Fact]
    public async Task TheSignInSentToTheInterop_CarriesExtraScopesToConsent_InItsAdditionalRequestParameters()
    {
        // What RemoteAuthenticationService hands AuthenticationService.signIn (JSInterop, camelCase): the script reads
        // `interactiveRequest.additionalRequestParameters` and spreads it into MSAL.js' loginRedirect request.
        var inner = new RecordingService();
        var service = new SignInConsentAuthenticationService(inner, [NeutralOperatorScope]);
        await service.SignInAsync(Context());

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(inner.Calls.Single().Context, InteropJson));

        var request = json.RootElement.GetProperty("interactiveRequest");
        request.GetProperty("interaction").GetString().Should().Be("SignIn");
        request.GetProperty("additionalRequestParameters").GetProperty("extraScopesToConsent")
            .EnumerateArray().Select(e => e.GetString()).Should().Equal(NeutralOperatorScope);
    }

    [Fact]
    public async Task ASignInStartedByNavigateToLogin_GetsTheScopes_AfterItsHistoryStateRoundTrip()
    {
        // NavigateToLogin keeps the request in the history entry's state; RemoteAuthenticatorView reads it back from there.
        var navigation = new FakeNavigation();
        navigation.NavigateToLogin("authentication/login");
        var fromHistory = JsonSerializer.Deserialize<InteractiveRequestOptions>(navigation.LastHistoryEntryState!);
        fromHistory!.Interaction.Should().Be(InteractionType.SignIn);

        var inner = new RecordingService();
        await new SignInConsentAuthenticationService(inner, [NeutralOperatorScope]).SignInAsync(Context(fromHistory));

        ExtraScopes(inner.Calls.Single().Context.InteractiveRequest).Should().Equal(NeutralOperatorScope);
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value, StringComparer.Ordinal)).Build();

    private static ServiceProvider Composed(IConfiguration configuration, RecordingService msal)
    {
        var services = new ServiceCollection();
        services.AddSingleton<NavigationManager>(new FakeNavigation());
        // Stands in for the MSAL RemoteAuthenticationService (registered first, so AddMsalAuthentication's TryAdd keeps it).
        services.AddScoped<AuthenticationStateProvider>(_ => msal);
        new EntraCiamWasmAuthenticationProvider().AddAuthentication(services, configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task TheWebSignIn_AsksConsentForTheRouteAndIpBillingScopes_NotTheKernels()
    {
        var msal = new RecordingService();
        using var provider = Composed(Configuration(
            ("GeoAssetsServer:BaseUrl", "http://gw/"),
            ("GeoAssetsServer:ApiScope", KernelScope),
            ("GeoAssetsServer:RouteScopes:0:PathPrefix", "/api/v/neutral-operator/"),
            ("GeoAssetsServer:RouteScopes:0:Scope", NeutralOperatorScope),
            ("GeoAssetsServer:RouteScopes:1:PathPrefix", "/api/ip-billing/"),
            ("GeoAssetsServer:RouteScopes:1:Scope", IpBillingScope),
            ("GeoAssetsServer:RouteScopes:2:PathPrefix", "/api/geoassets/"),
            ("GeoAssetsServer:RouteScopes:2:Scope", KernelScope),
            ("GeoAssetsIpBillingServer:ApiScope", IpBillingScope)), msal);
        var service = provider.GetRequiredService<IRemoteAuthenticationService<RemoteAuthenticationState>>();

        service.Should().BeOfType<SignInConsentAuthenticationService>()
            .Which.Scopes.Should().Equal(IpBillingScope, NeutralOperatorScope);

        await service.SignInAsync(Context());
        ExtraScopes(msal.Calls.Single().Context.InteractiveRequest).Should().Equal(IpBillingScope, NeutralOperatorScope);
    }

    [Fact]
    public void WithOnlyTheKernelsScope_TheSignInIsTheMsalServicesOwn()
    {
        var msal = new RecordingService();
        using var provider = Composed(Configuration(
            ("GeoAssetsServer:BaseUrl", "http://gw/"),
            ("GeoAssetsServer:ApiScope", KernelScope),
            ("GeoAssetsServer:RouteScopes:0:PathPrefix", "/api/v/neutral-operator/"),
            ("GeoAssetsServer:RouteScopes:0:Scope", ""),
            ("GeoAssetsIpBillingServer:ApiScope", "")), msal);

        provider.GetRequiredService<IRemoteAuthenticationService<RemoteAuthenticationState>>().Should().BeSameAs(msal);
    }
}
