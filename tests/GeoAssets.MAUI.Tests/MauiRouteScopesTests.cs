using FluentAssertions;
using GeoAssets.Identity.Authentication;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-597: MAUI's shipped <c>appsettings.json</c> names a route scope for <c>/api/ip-billing/</c> as it does for
/// NeutralOperator, so a build that sets it asks for the IpBilling API's token there (and consents to it at sign-in), and
/// the blank default changes nothing.
/// </summary>
public sealed class MauiRouteScopesTests
{
    private static readonly Uri Gateway = new("http://localhost:5070");
    private const string KernelScope = "api://kernel/access_as_user";
    private const string IpBillingScope = "api://ip-billing/access_as_user";

    private static IConfiguration Settings(params KeyValuePair<string, string?>[] local) =>
        new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(FindRepositoryRoot(), "apps", "GeoAssets.MAUI", "appsettings.json"), optional: false)
            .AddInMemoryCollection(local)
            .Build();

    private static int IpBillingIndex(IConfiguration settings) =>
        settings.GetSection("GeoAssetsServer:RouteScopes").GetChildren()
            .Select((route, index) => (route, index))
            .Single(r => string.Equals(r.route["PathPrefix"], "/api/ip-billing/", StringComparison.Ordinal)).index;

    [Fact]
    public void ScopeSetForTheIpBillingRoute_IsAskedOnIpBillingPaths_AndTheKernelsElsewhere()
    {
        var index = IpBillingIndex(Settings());
        var settings = Settings(
            new("GeoAssetsServer:ApiScope", KernelScope),
            new($"GeoAssetsServer:RouteScopes:{index}:Scope", IpBillingScope));

        var routes = ApiScopeRoutes.FromConfiguration(settings.GetSection("GeoAssetsServer"), Gateway);

        routes.ScopeFor(new Uri(Gateway, "/api/ip-billing/workflow/service-orders")).Should().Be(IpBillingScope);
        routes.ScopeFor(new Uri(Gateway, "/api/workflow/service-orders")).Should().Be(KernelScope);
        routes.AdditionalScopes.Should().Contain(IpBillingScope, "MAUI's sign-in consents to every route scope");
    }

    [Fact]
    public void TheShippedBlankDefault_ChangesNothing()
    {
        var settings = Settings(new KeyValuePair<string, string?>("GeoAssetsServer:ApiScope", KernelScope));

        var routes = ApiScopeRoutes.FromConfiguration(settings.GetSection("GeoAssetsServer"), Gateway);

        routes.ScopeFor(new Uri(Gateway, "/api/ip-billing/workflow/service-orders")).Should().Be(KernelScope);
        routes.AdditionalScopes.Should().BeEmpty();
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("GeoAssets.sln not found above the test output.");
    }
}
