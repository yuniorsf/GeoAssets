using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using GeoAssets.Identity.Authentication;
using GeoAssets.Shared.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GeoAssets.Web.Tests.Extensions;

/// <summary>
/// XD01-384: <c>appsettings.Production.json.template</c> — rendered by the Web container's nginx (<c>envsubst</c>) at start —
/// holds a placeholder for every REST base URL the Web reads, the gateway's for all but IP billing's own, and no hardcoded host.
/// </summary>
public sealed class ProductionSettingsTemplateTests
{
    private const string GatewayUrl = "https://gateway.example.test";
    private const string IpBillingUrl = "https://ipbilling.example.test";
    private const string CiamAuthority = "https://tenant.ciamlogin.example.test/00000000-0000-0000-0000-000000000001";
    private const string CiamClientId = "00000000-0000-0000-0000-000000000002";
    private const string ApiScope = "api://00000000-0000-0000-0000-000000000003/access_as_user";
    private const string IpBillingApiScope = "api://00000000-0000-0000-0000-000000000004/access_as_user";
    private const string NeutralOperatorApiScope = "api://00000000-0000-0000-0000-000000000005/access_as_user";
    private const string NeutralOperatorRoutePrefix = "/api/v/neutral-operator/";
    private const string IpBillingRoutePrefix = "/api/ip-billing/";

    private static readonly Regex Placeholder = new(@"\$\{(?<name>[A-Z_]+)\}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));
    private static readonly Regex ConfigurationRead = new("""Configuration\["(?<key>[A-Za-z:]+(?:BaseUrl))"\]""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("GeoAssets.sln was not found above the test output.");
    }

    private static string Template() => File.ReadAllText(Path.Combine(Root(), "apps", "GeoAssets.Web", "appsettings.Production.json.template"));

    private const string AppInsightsConnectionString = "InstrumentationKey=00000000-0000-0000-0000-000000000000;IngestionEndpoint=https://ingest.example.test/";

    private static string Rendered(string appInsightsConnectionString = AppInsightsConnectionString, string telemetryExport = "false", string renderMode = "MapLibre", string iconOrigins = "", string neutralOperatorApiScope = NeutralOperatorApiScope, string ipBillingApiScope = IpBillingApiScope) => Template()
        .Replace("${GEOASSETS_NEUTRAL_OPERATOR_API_SCOPE}", neutralOperatorApiScope, StringComparison.Ordinal)
        .Replace("${GEOASSETS_MAP_ICON_ORIGINS}", iconOrigins, StringComparison.Ordinal)
        .Replace("${GEOASSETS_TELEMETRY_EXPORT}", telemetryExport, StringComparison.Ordinal)
        .Replace("${GEOASSETS_MAP_RENDER_MODE}", renderMode, StringComparison.Ordinal)
        .Replace("${GEOASSETS_GATEWAY_URL}", GatewayUrl, StringComparison.Ordinal)
        .Replace("${GEOASSETS_IPBILLING_SERVER_URL}", IpBillingUrl, StringComparison.Ordinal)
        .Replace("${GEOASSETS_APPINSIGHTS_CONNECTION_STRING}", appInsightsConnectionString, StringComparison.Ordinal)
        .Replace("${GEOASSETS_CIAM_AUTHORITY}", CiamAuthority, StringComparison.Ordinal)
        .Replace("${GEOASSETS_CIAM_CLIENT_ID}", CiamClientId, StringComparison.Ordinal)
        .Replace("${GEOASSETS_API_SCOPE}", ApiScope, StringComparison.Ordinal)
        .Replace("${GEOASSETS_IPBILLING_API_SCOPE}", ipBillingApiScope, StringComparison.Ordinal);

    private static string ValueOf(JsonElement root, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var element = root;
        foreach (var part in key.Split(':')) element = element.GetProperty(part);
        return element.GetString()!;
    }

    [Fact]
    public void TheRenderedTemplate_IsValidJson_WithNoPlaceholderLeft()
    {
        var rendered = Rendered();

        var act = () => JsonDocument.Parse(rendered);

        act.Should().NotThrow();
        Placeholder.IsMatch(rendered).Should().BeFalse("every placeholder has a variable the container sets");
    }

    [Fact]
    public void TheTemplate_UsesOnlyTheDocumentedVariables()
    {
        Placeholder.Matches(Template()).Select(m => m.Groups["name"].Value).Distinct(StringComparer.Ordinal)
            .Should().BeEquivalentTo(
                "GEOASSETS_GATEWAY_URL", "GEOASSETS_IPBILLING_SERVER_URL", "GEOASSETS_APPINSIGHTS_CONNECTION_STRING", "GEOASSETS_TELEMETRY_EXPORT",
                "GEOASSETS_CIAM_AUTHORITY", "GEOASSETS_CIAM_CLIENT_ID", "GEOASSETS_API_SCOPE", "GEOASSETS_IPBILLING_API_SCOPE",
                "GEOASSETS_NEUTRAL_OPERATOR_API_SCOPE",
                "GEOASSETS_MAP_RENDER_MODE", "GEOASSETS_MAP_ICON_ORIGINS");
    }

    [Theory]
    [InlineData(AppInsightsConnectionString)]
    [InlineData("")]
    public void TheAppInsightsConnectionString_RendersFromItsVariable_BlankWhenUnset(string connectionString)
    {
        using var document = JsonDocument.Parse(Rendered(connectionString));

        ValueOf(document.RootElement, "Observability:AzureMonitor:ConnectionString").Should().Be(connectionString);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public void TheTelemetryExportSwitch_RendersFromItsVariable(string telemetryExport)
    {
        using var document = JsonDocument.Parse(Rendered(telemetryExport: telemetryExport));

        ValueOf(document.RootElement, "Observability:ExportEnabled").Should().Be(telemetryExport);
    }

    [Fact]
    public void TheWebContainer_DefaultsTheTelemetryExportSwitchToOff()
    {
        var dockerfile = File.ReadAllText(Path.Combine(Root(), "apps", "GeoAssets.Web", "Dockerfile"));

        dockerfile.Should().Contain("GEOASSETS_TELEMETRY_EXPORT=false");
    }

    [Theory]
    [InlineData("MapLibre")]
    [InlineData("Canvas")]
    public void TheMapRenderMode_RendersFromItsVariable_AsAModeTheMapKnows(string renderMode)
    {
        using var document = JsonDocument.Parse(Rendered(renderMode: renderMode));

        var rendered = ValueOf(document.RootElement, "MapInterop:RenderMode");
        rendered.Should().Be(renderMode);
        Enum.TryParse<GeoAssets.Shared.Services.MapRenderMode>(rendered, ignoreCase: true, out _).Should().BeTrue();
    }

    [Fact]
    public void TheWebContainer_DefaultsTheMapRenderModeToMapLibre()
    {
        var dockerfile = File.ReadAllText(Path.Combine(Root(), "apps", "GeoAssets.Web", "Dockerfile"));
        var compose = File.ReadAllText(Path.Combine(Root(), "deploy", "web", "docker-compose.yaml"));

        dockerfile.Should().Contain("GEOASSETS_MAP_RENDER_MODE=MapLibre");
        compose.Should().Contain("GEOASSETS_MAP_RENDER_MODE: ${GEOASSETS_MAP_RENDER_MODE:-MapLibre}");
    }

    private static MapInteropOptions BoundMapInterop(string rendered)
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(rendered));
        var configuration = new ConfigurationBuilder().AddJsonStream(stream).Build();
        var options = new MapInteropOptions();
        configuration.GetSection("MapInterop").Bind(options);
        return options;
    }

    [Fact]
    public void TheIconOrigins_RenderedFromItsVariable_ReachMapLibreOptions_AsNormalizedOrigins()
    {
        var options = BoundMapInterop(Rendered(iconOrigins: "https://icons.example.test, https://cdn.example.test:8443/"));

        MapLibreOptions.IconOriginsOf(options.MapLibre.IconOrigins, out var invalid)
            .Should().Equal("https://icons.example.test", "https://cdn.example.test:8443");
        invalid.Should().BeEmpty();
    }

    [Fact]
    public void TheIconOrigins_RenderedBlank_AreNone()
    {
        var options = BoundMapInterop(Rendered(iconOrigins: string.Empty));

        MapLibreOptions.IconOriginsOf(options.MapLibre.IconOrigins, out var invalid).Should().BeEmpty();
        invalid.Should().BeEmpty();
    }

    [Fact]
    public void TheWebContainer_DefaultsTheIconOriginsToNone()
    {
        var dockerfile = File.ReadAllText(Path.Combine(Root(), "apps", "GeoAssets.Web", "Dockerfile"));
        var compose = File.ReadAllText(Path.Combine(Root(), "deploy", "web", "docker-compose.yaml"));
        var environment = File.ReadAllText(Path.Combine(Root(), "deploy", "web", ".env.example"));

        dockerfile.Should().Contain("GEOASSETS_MAP_ICON_ORIGINS=");
        compose.Should().Contain("GEOASSETS_MAP_ICON_ORIGINS: ${GEOASSETS_MAP_ICON_ORIGINS:-}");
        environment.Should().Contain("GEOASSETS_MAP_ICON_ORIGINS=");
    }

    [Theory]
    [InlineData("AzureAdCiam:Authority", CiamAuthority)]
    [InlineData("AzureAdCiam:ClientId", CiamClientId)]
    [InlineData("GeoAssetsServer:ApiScope", ApiScope)]
    [InlineData("GeoAssetsIpBillingServer:ApiScope", IpBillingApiScope)]
    public void EachSignInSetting_RendersFromItsVariable(string key, string expected)
    {
        ArgumentNullException.ThrowIfNull(key);
        using var document = JsonDocument.Parse(Rendered());

        ValueOf(document.RootElement, key).Should().Be(expected);
    }

    private static ApiScopeRoutes BoundApiScopeRoutes(string rendered)
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(rendered));
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(Root(), "apps", "GeoAssets.Web", "wwwroot", "appsettings.json"), optional: false)
            .AddJsonStream(stream)
            .Build();
        return ApiScopeRoutes.FromConfiguration(configuration.GetSection("GeoAssetsServer"), new Uri(GatewayUrl));
    }

    [Fact]
    public void TheNeutralOperatorScope_RenderedFromItsVariable_IsTheRouteScopeOfItsGatewayRoutes_OverAppsettings()
    {
        var routes = BoundApiScopeRoutes(Rendered());

        routes.Routes.Should().ContainSingle(r => string.Equals(r.PathPrefix, NeutralOperatorRoutePrefix, StringComparison.Ordinal))
            .Which.Should().Be(new ApiScopeRoute(NeutralOperatorRoutePrefix, NeutralOperatorApiScope));
        routes.AdditionalScopes.Should().Contain(NeutralOperatorApiScope);
        routes.ScopeFor(new Uri($"{GatewayUrl}{NeutralOperatorRoutePrefix}workflow/service-orders")).Should().Be(NeutralOperatorApiScope);
    }

    [Fact]
    public void TheNeutralOperatorScope_RenderedBlank_LeavesItsRoutesOnTheKernelScope()
    {
        var routes = BoundApiScopeRoutes(Rendered(neutralOperatorApiScope: ""));

        routes.Routes.Should().NotContain(r => string.Equals(r.PathPrefix, NeutralOperatorRoutePrefix, StringComparison.Ordinal));
        routes.ScopeFor(new Uri($"{GatewayUrl}{NeutralOperatorRoutePrefix}workflow/service-orders")).Should().Be(ApiScope);
    }

    [Fact]
    public void TheIpBillingScope_RenderedFromItsVariable_IsTheRouteScopeOfItsGatewayRoutes_OverAppsettings()
    {
        var routes = BoundApiScopeRoutes(Rendered());

        routes.Routes.Should().ContainSingle(r => string.Equals(r.PathPrefix, IpBillingRoutePrefix, StringComparison.Ordinal))
            .Which.Should().Be(new ApiScopeRoute(IpBillingRoutePrefix, IpBillingApiScope));
        routes.AdditionalScopes.Should().BeEquivalentTo([NeutralOperatorApiScope, IpBillingApiScope]);
        routes.ScopeFor(new Uri($"{GatewayUrl}{IpBillingRoutePrefix}workflow/service-orders/by-order-type/ip-levantamento"))
            .Should().Be(IpBillingApiScope, "the descriptor-routed IP-billing order reads go to IpBilling.Server under its own API's token (XD01-562)");
        routes.ScopeFor(new Uri($"{GatewayUrl}/api/workflow/service-orders")).Should().Be(ApiScope);
    }

    [Fact]
    public void TheIpBillingScope_RenderedBlank_LeavesItsRoutesOnTheKernelScope()
    {
        var routes = BoundApiScopeRoutes(Rendered(ipBillingApiScope: ""));

        routes.Routes.Should().NotContain(r => string.Equals(r.PathPrefix, IpBillingRoutePrefix, StringComparison.Ordinal));
        routes.ScopeFor(new Uri($"{GatewayUrl}{IpBillingRoutePrefix}workflow/service-orders/lev-1")).Should().Be(ApiScope);
    }

    [Fact]
    public void EveryVerticalScope_RenderedBlank_LeavesEveryRouteOnTheKernelScope()
    {
        var routes = BoundApiScopeRoutes(Rendered(neutralOperatorApiScope: "", ipBillingApiScope: ""));

        routes.HasRouteScopes.Should().BeFalse();
        routes.AllScopes.Should().Equal(ApiScope);
    }

    [Fact]
    public void TheWebContainer_DefaultsTheNeutralOperatorScopeToBlank()
    {
        var dockerfile = File.ReadAllText(Path.Combine(Root(), "apps", "GeoAssets.Web", "Dockerfile"));
        var compose = File.ReadAllText(Path.Combine(Root(), "deploy", "web", "docker-compose.yaml"));
        var environment = File.ReadAllText(Path.Combine(Root(), "deploy", "web", ".env.example"));

        dockerfile.Should().Contain("GEOASSETS_NEUTRAL_OPERATOR_API_SCOPE= \\");
        compose.Should().Contain("GEOASSETS_NEUTRAL_OPERATOR_API_SCOPE: ${GEOASSETS_NEUTRAL_OPERATOR_API_SCOPE:-}");
        environment.Should().Contain("GEOASSETS_NEUTRAL_OPERATOR_API_SCOPE=\n");
    }

    [Fact]
    public void TheTemplate_HasNoHardcodedHost()
    {
        var template = Template();

        template.Should().NotContain("http://").And.NotContain("https://").And.NotContainEquivalentOf("localhost").And.NotContain("YOUR_");
    }

    [Fact]
    public void EveryBaseUrlTheWebProgramReads_HasAKeyInTheTemplate_AnAbsoluteUrl_Once_Rendered()
    {
        var program = File.ReadAllText(Path.Combine(Root(), "apps", "GeoAssets.Web", "Program.cs"));
        var keys = ConfigurationRead.Matches(program).Select(m => m.Groups["key"].Value).Distinct(StringComparer.Ordinal).ToList();
        using var document = JsonDocument.Parse(Rendered());

        keys.Should().Contain(["GeoAssetsServer:BaseUrl", "GeoAssetsIpBillingServer:BaseUrl", "ServiceOrders:ApiBaseUrl", "Projects:ApiBaseUrl"]);
        foreach (var key in keys)
        {
            var value = ValueOf(document.RootElement, key);
            Uri.TryCreate(value, UriKind.Absolute, out var uri).Should().BeTrue($"{key} must render to an absolute URL, was '{value}'");
            uri!.Scheme.Should().Be("https");
        }
    }

    [Theory]
    [InlineData("GeoAssetsServer:BaseUrl", GatewayUrl)]
    [InlineData("Api:BaseUrl", $"{GatewayUrl}/api/geoassets")]
    [InlineData("ServiceOrders:ApiBaseUrl", $"{GatewayUrl}/api/workflow")]
    [InlineData("Projects:ApiBaseUrl", $"{GatewayUrl}/api/projects")]
    [InlineData("GeoAssetsIpBillingServer:BaseUrl", IpBillingUrl)]
    public void EachBaseUrl_RendersToTheGatewayOrigin_AndItsKernelRoute(string key, string expected)
    {
        ArgumentNullException.ThrowIfNull(key);
        using var document = JsonDocument.Parse(Rendered());

        ValueOf(document.RootElement, key).Should().Be(expected);
    }

    [Fact]
    public void TheWebContainer_RendersTheTemplate_FromItsEnvironment()
    {
        var dockerfile = File.ReadAllText(Path.Combine(Root(), "apps", "GeoAssets.Web", "Dockerfile"));

        dockerfile.Should().Contain("appsettings.Production.json.template /etc/nginx/templates/appsettings.Production.json.template");
        dockerfile.Should().Contain("NGINX_ENVSUBST_OUTPUT_DIR=/usr/share/nginx/html");
        dockerfile.Should().Contain("GEOASSETS_GATEWAY_URL=");
        foreach (var variable in Placeholder.Matches(Template()).Select(m => m.Groups["name"].Value).Distinct(StringComparer.Ordinal))
            dockerfile.Should().Contain($"{variable}=", "envsubst leaves an unset variable's placeholder in place");
    }
}
