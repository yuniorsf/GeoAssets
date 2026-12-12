using System.Net;
using System.Xml.Linq;
using FluentAssertions;
using GeoAssets.MAUI.Extensions;
using GeoAssets.MAUI.Services.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensibility;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-656: the E2E settings profile (<c>appsettings.E2E.json</c>, embedded only by <c>-p:GeoAssetsSettingsProfile=E2E</c>)
/// and <c>AzureAdCiamMaui:InstanceDiscovery</c>, which lets MSAL sign in against the E2E stack's test identity provider.
/// </summary>
public sealed class MauiE2ESettingsProfileTests
{
    private const string AppId = "com.geoassets.app";
    private const string ClientId = "66666666-0000-4000-8000-000000000656";
    private const string TestAuthority = "https://localhost:18085/e2e00000-0000-4000-8000-000000000531";

    [Fact]
    public void InstanceDiscovery_IsOnUnlessTheSettingTurnsItOff()
    {
        Read(instanceDiscovery: null).Settings!.InstanceDiscovery.Should().BeTrue();
        Read(instanceDiscovery: "true").Settings!.InstanceDiscovery.Should().BeTrue();
        Read(instanceDiscovery: "false").Settings!.InstanceDiscovery.Should().BeFalse();
        Read(instanceDiscovery: " False ").Settings!.InstanceDiscovery.Should().BeFalse();
    }

    [Fact]
    public void InstanceDiscovery_NotABoolean_IsAProblemNamingTheKey()
    {
        var result = Read(instanceDiscovery: "maybe");

        result.Settings.Should().BeNull();
        result.Problem.Should().Contain("AzureAdCiamMaui:InstanceDiscovery");
    }

    [Fact]
    public async Task DiscoveryOff_SignsInAgainstTheConfiguredAuthorityWithoutAskingMicrosoft()
    {
        var http = new RecordingHttpClientFactory();
        var client = MauiMsalClient.Create(Read(instanceDiscovery: "false"), configurePlatform: b => b.WithHttpClientFactory(http));

        await SignInAsync(client);

        http.Requests.Should().NotBeEmpty();
        http.Requests.Should().OnlyContain(u => string.Equals(u.Authority, "localhost:18085", StringComparison.Ordinal));
        http.Requests[0].AbsolutePath.Should().Be("/e2e00000-0000-4000-8000-000000000531/oauth2/v2.0/token");
    }

    [Fact]
    public async Task DiscoveryOn_AsksMicrosoftAboutTheAuthorityFirst()
    {
        var http = new RecordingHttpClientFactory();
        var client = MauiMsalClient.Create(Read(instanceDiscovery: null), configurePlatform: b => b.WithHttpClientFactory(http));

        await SignInAsync(client);

        http.Requests.Should().NotBeEmpty();
        http.Requests[0].Host.Should().Be("login.microsoftonline.com");
        http.Requests[0].AbsolutePath.Should().EndWith("/discovery/instance");
    }

    [Fact]
    public void CommittedE2EProfile_OverTheShippedSettings_SignsInAgainstTheTestStack()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(MauiDirectory(), "appsettings.json"), optional: false)
            .AddJsonFile(Path.Combine(MauiDirectory(), "appsettings.E2E.json"), optional: false)
            .Build();

        var settings = MauiMsalSettings.Read(configuration, AppId).Settings;

        settings.Should().NotBeNull();
        settings!.ClientId.Should().Be(ClientId);
        settings.Authority.Should().Be(new Uri(TestAuthority));
        settings.InstanceDiscovery.Should().BeFalse();
        configuration["GeoAssetsServer:BaseUrl"].Should().Be("http://localhost:18090");
        configuration["FieldServiceServer:BaseUrl"].Should().Be("http://localhost:18090");
        configuration["ServiceOrders:ApiBaseUrl"].Should().Be("http://localhost:18090/api/workflow");
        configuration["GeoAssetsServer:ApiScope"].Should().Be("api://11111111-0000-4000-8000-000000000526/access_as_user");
        RouteScopes(configuration).Should().Equal(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["/api/v/neutral-operator/"] = "api://22222222-0000-4000-8000-000000000526/access_as_user",
            ["/api/ip-billing/"] = "api://33333333-0000-4000-8000-000000000526/access_as_user",
            ["/api/field-service/"] = "api://44444444-0000-4000-8000-000000000526/access_as_user",
        });
    }

    [Fact]
    public void Csproj_EmbedsTheProfileOnlyWhenABuildNamesOne_UnderTheNameTheAppReads()
    {
        var resource = Csproj().Descendants()
            .Where(e => string.Equals(e.Name.LocalName, "EmbeddedResource", StringComparison.Ordinal))
            .Single(e => ((string?)e.Attribute("Include") ?? string.Empty).Contains("$(GeoAssetsSettingsProfile)", StringComparison.Ordinal));

        ((string?)resource.Attribute("Condition")).Should().Be("'$(GeoAssetsSettingsProfile)' != ''");
        resource.Elements().Single(e => string.Equals(e.Name.LocalName, "LogicalName", StringComparison.Ordinal)).Value
            .Should().Be(MauiEmbeddedSettings.ProfileAppSettingsResourceName);
        Csproj().Descendants()
            .Where(e => string.Equals(e.Name.LocalName, "Content", StringComparison.Ordinal))
            .Should().Contain(e => string.Equals((string?)e.Attribute("Remove"), "appsettings.E2E.json", StringComparison.Ordinal));
    }

    [Fact]
    public void TheProfile_IsReadLast_OverTheLocalSettings()
    {
        var program = File.ReadAllText(Path.Combine(MauiDirectory(), "MauiProgram.cs"));

        var local = program.IndexOf("MauiEmbeddedSettings.LocalAppSettingsResourceName", StringComparison.Ordinal);
        var profile = program.IndexOf("MauiEmbeddedSettings.ProfileAppSettingsResourceName", StringComparison.Ordinal);
        local.Should().BePositive();
        profile.Should().BeGreaterThan(local);
        MauiEmbeddedSettings.ProfileAppSettingsResourceName.Should().Be("GeoAssets.MAUI.appsettings.Profile.json");
    }

    private static MauiMsalSettingsResult Read(string? instanceDiscovery) =>
        MauiMsalSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["AzureAdCiamMaui:ClientId"] = ClientId,
            ["AzureAdCiamMaui:Authority"] = TestAuthority,
            ["AzureAdCiamMaui:InstanceDiscovery"] = instanceDiscovery,
        }).Build(), AppId);

    private static async Task SignInAsync(MauiMsalClient client)
    {
        var app = client.GetRequiredApplication();
        try
        {
            await app.AcquireTokenInteractive(["api://11111111-0000-4000-8000-000000000526/access_as_user"])
                .WithCustomWebUi(new CodeReturningWebUi())
                .ExecuteAsync();
        }
        catch (MsalException)
        {
            // The recording client answers 404 to everything: only the requests MSAL made are under test.
        }
    }

    private static Dictionary<string, string> RouteScopes(IConfiguration configuration) =>
        configuration.GetSection("GeoAssetsServer:RouteScopes").GetChildren()
            .ToDictionary(e => e["PathPrefix"]!, e => e["Scope"]!, StringComparer.Ordinal);

    private static XDocument Csproj() => XDocument.Load(Path.Combine(MauiDirectory(), "GeoAssets.MAUI.csproj"));

    private static string MauiDirectory()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GeoAssets.sln")))
            root = root.Parent;
        root.Should().NotBeNull();
        return Path.Combine(root!.FullName, "apps", "GeoAssets.MAUI");
    }

    /// <summary>Answers MSAL's authorization request with a code, as the identity provider would after sign-in.</summary>
    private sealed class CodeReturningWebUi : ICustomWebUi
    {
        public Task<Uri> AcquireAuthorizationCodeAsync(Uri authorizationUri, Uri redirectUri, CancellationToken cancellationToken)
        {
            var state = authorizationUri.Query.TrimStart('?').Split('&')
                .Select(pair => pair.Split('=', 2))
                .Single(pair => string.Equals(pair[0], "state", StringComparison.Ordinal))[1];
            return Task.FromResult(new Uri($"{redirectUri}?code=authorization-code&state={state}"));
        }
    }

    /// <summary>MSAL's HTTP client: records every request and answers 404.</summary>
    private sealed class RecordingHttpClientFactory : HttpMessageHandler, IMsalHttpClientFactory
    {
        public List<Uri> Requests { get; } = [];

        public HttpClient GetHttpClient() => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
        }
    }
}
