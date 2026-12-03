using System.Net;
using FluentAssertions;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Workflow.Targets;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Workflow.Rest.Tests;

/// <summary>
/// <see cref="KernelClientServiceExtensions.AddKernelServiceCallerClients"/> (XD01-382): the machine-to-machine clients of the kernel (the target ledger, the bootstrap registration and, since XD01-385, the organization grants) are
/// registered against its root URL — and a URL that is not an absolute HTTP(S) one is refused at startup, not at the first call.
/// </summary>
public sealed class KernelClientServiceExtensionsTests
{
    private static ServiceProvider Provider(string url, RecordingKernelHandler handler, bool withTokens = false)
    {
        var services = new ServiceCollection();
        if (withTokens) services.AddSingleton<IServiceAuthTokenProvider, FakeServiceAuthTokenProvider>();
        services.AddKernelServiceCallerClients(url);
        services.AddHttpClient(KernelClientServiceExtensions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    private static RecordingKernelHandler NoContent() => new(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AddKernelServiceCallerClients_WithABlankUrl_Throws(string url)
    {
        var act = () => new ServiceCollection().AddKernelServiceCallerClients(url);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AddKernelServiceCallerClients_WithoutAUrl_Throws()
    {
        var act = () => new ServiceCollection().AddKernelServiceCallerClients(null!);

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("kernel")]
    [InlineData("/api/geoassets")]
    [InlineData("geoassets-server:8080")]
    [InlineData("ftp://kernel.test")]
    [InlineData("file:///kernel")]
    [InlineData("not a url")]
    [InlineData("http://")]
    public void AddKernelServiceCallerClients_WithAnUrlThatIsNotAbsoluteHttpOrHttps_Throws(string url)
    {
        var act = () => new ServiceCollection().AddKernelServiceCallerClients(url);

        act.Should().Throw<ArgumentException>().WithMessage($"*'{url}'*absolute HTTP(S) URL*");
    }

    [Fact]
    public void AddKernelServiceCallerClients_WithoutServices_Throws()
    {
        var act = () => KernelClientServiceExtensions.AddKernelServiceCallerClients(null!, "http://kernel.test");

        act.Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData("http://geoassets-server:8080")]
    [InlineData("http://geoassets-server:8080/")]
    [InlineData("https://kernel.example.org")]
    [InlineData("HTTP://KERNEL.TEST")]
    public void AddKernelServiceCallerClients_WithAnAbsoluteHttpUrl_RegistersTheServiceCallerClients(string url)
    {
        using var provider = Provider(url, NoContent());

        provider.GetRequiredService<ITargetLedgerClient>().Should().BeOfType<RestTargetLedgerClient>();
        provider.GetRequiredService<IVerticalRegistrationClient>().Should().BeOfType<RestVerticalRegistrationClient>();
        provider.GetRequiredService<IOrganizationGrantClient>().Should().BeOfType<RestOrganizationGrantClient>();
    }

    [Theory]
    [InlineData("http://geoassets-server:8080", "http://geoassets-server:8080/api/registry/verticals/neutral-operator/order-types")]
    [InlineData("http://geoassets-server:8080/", "http://geoassets-server:8080/api/registry/verticals/neutral-operator/order-types")]
    [InlineData("https://gateway.test/kernel", "https://gateway.test/kernel/api/registry/verticals/neutral-operator/order-types")]
    public async Task TheClients_AreRelativeToTheKernelsRoot_WhetherOrNotTheUrlEndsWithASlash(string url, string expected)
    {
        var handler = NoContent();
        using var provider = Provider(url, handler);

        await provider.GetRequiredService<IVerticalRegistrationClient>().PublishOrderTypesAsync("neutral-operator", [], null, CancellationToken.None);

        handler.Requests.Single().Original.Should().Be(expected);
    }

    [Fact]
    public async Task TheLedgerClient_UsesTheSameRoot_AndTheRegisteredServiceTokenProvider()
    {
        var handler = new RecordingKernelHandler(_ => RecordingKernelHandler.Json(
            HttpStatusCode.OK, """{ "verticalId": "neutral-operator", "orderId": "ord-1", "changed": 0, "targets": [] }"""));
        using var provider = Provider("http://geoassets-server:8080", handler, withTokens: true);

        await provider.GetRequiredService<ITargetLedgerClient>()
            .ReleaseAsync(new TargetLedgerKey("neutral-operator", "ord-1"), Guid.NewGuid(), null, null, null, CancellationToken.None);

        var request = handler.Requests.Should().ContainSingle().Subject;
        request.Original.Should().Be("http://geoassets-server:8080/api/targets/ledger/neutral-operator/ord-1/release");
        request.Authorization.Should().Be("Bearer service-token-1");
    }

    [Fact]
    public async Task WithoutARegisteredTokenProvider_TheClientsSendNoAuthorization()
    {
        var handler = NoContent();
        using var provider = Provider("http://geoassets-server:8080", handler);

        await provider.GetRequiredService<IVerticalRegistrationClient>().PublishOrderTypesAsync("neutral-operator", [], null, CancellationToken.None);

        handler.Requests.Single().Authorization.Should().BeNull();
    }

    // ── The gateway (XD01-520) ──────────────────────────────────────────────────

    private static ServiceProvider GatewayProvider(string? gatewayUrl, RecordingKernelHandler kernel, RecordingKernelHandler gateway)
    {
        var services = new ServiceCollection();
        services.AddKernelServiceCallerClients("http://geoassets-server:8080", gatewayUrl);
        services.AddHttpClient(KernelClientServiceExtensions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => kernel);
        services.AddHttpClient(KernelClientServiceExtensions.GatewayHttpClientName).ConfigurePrimaryHttpMessageHandler(() => gateway);
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("http://geoassets-gateway:8080", "http://geoassets-gateway:8080/api/registry/verticals/neutral-operator/order-types")]
    [InlineData("http://geoassets-gateway:8080/", "http://geoassets-gateway:8080/api/registry/verticals/neutral-operator/order-types")]
    public async Task WithAGateway_ASilosCalls_AreRelativeToTheGatewaysRoot_AndTheKernelsToTheKernels(string gatewayUrl, string expected)
    {
        var kernel = NoContent();
        var gateway = NoContent();
        using var provider = GatewayProvider(gatewayUrl, kernel, gateway);
        var client = provider.GetRequiredService<IVerticalRegistrationClient>();

        await client.PublishOrderTypesAsync("neutral-operator", [], "coelba.local", CancellationToken.None);
        await client.PublishOrderTypesAsync("neutral-operator", [], null, CancellationToken.None);

        gateway.Requests.Single().Original.Should().Be(expected);
        kernel.Requests.Single().Original.Should().Be("http://geoassets-server:8080/api/registry/verticals/neutral-operator/order-types");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task WithoutAGateway_TheClientsServeTheKernel_AndRefuseASilo(string? gatewayUrl)
    {
        var kernel = new RecordingKernelHandler(_ => RecordingKernelHandler.Json(
            HttpStatusCode.OK, """{ "verticalId": "neutral-operator", "orderId": "ord-1", "changed": 0, "targets": [] }"""));
        using var provider = GatewayProvider(gatewayUrl, kernel, NoContent());
        var ledger = provider.GetRequiredService<ITargetLedgerClient>();
        var key = new TargetLedgerKey("neutral-operator", "ord-1");

        await ledger.ReleaseAsync(key, Guid.NewGuid(), null, null, null, CancellationToken.None);
        var silo = () => ledger.ReleaseAsync(key, Guid.NewGuid(), "coelba.local", null, null, CancellationToken.None);

        kernel.Requests.Should().ContainSingle();
        await silo.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory]
    [InlineData("geoassets-gateway:8080")]
    [InlineData("ftp://gateway.test")]
    public void AGatewayThatIsNotAnAbsoluteHttpUrl_IsRefused(string gatewayUrl)
    {
        var act = () => new ServiceCollection().AddKernelServiceCallerClients("http://geoassets-server:8080", gatewayUrl);

        act.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("gatewayBaseUrl");
    }

    [Fact]
    public void TheClients_AreTransient_SoEachResolutionGetsAnHttpClientFromTheFactory()
    {
        using var provider = Provider("http://geoassets-server:8080", NoContent());

        provider.GetRequiredService<ITargetLedgerClient>().Should().NotBeSameAs(provider.GetRequiredService<ITargetLedgerClient>());
        provider.GetRequiredService<IVerticalRegistrationClient>().Should().NotBeSameAs(provider.GetRequiredService<IVerticalRegistrationClient>());
    }

    [Theory]
    [InlineData("http://geoassets-server:8080", "http://geoassets-server:8080/api/identity/organization-grants/revoke")]
    [InlineData("http://geoassets-server:8080/", "http://geoassets-server:8080/api/identity/organization-grants/revoke")]
    [InlineData("https://gateway.test/kernel", "https://gateway.test/kernel/api/identity/organization-grants/revoke")]
    public async Task TheGrantClient_IsRelativeToTheKernelsRoot_AndSendsTheRegisteredServiceToken(string url, string expected)
    {
        var handler = new RecordingKernelHandler(_ => RecordingKernelHandler.Json(HttpStatusCode.OK, """{ "revoked": 1 }"""));
        using var provider = Provider(url, handler, withTokens: true);

        var result = await provider.GetRequiredService<IOrganizationGrantClient>()
            .RevokeAsync(new OrganizationGrantKey(Guid.NewGuid(), Guid.NewGuid(), null, "3550308"), CancellationToken.None);

        result.Revoked.Should().Be(1);
        var request = handler.Requests.Should().ContainSingle().Subject;
        request.Original.Should().Be(expected);
        request.Authorization.Should().Be("Bearer service-token-1");
    }

    [Fact]
    public void TheGrantClient_IsTransient()
    {
        using var provider = Provider("http://geoassets-server:8080", NoContent());

        provider.GetRequiredService<IOrganizationGrantClient>().Should().NotBeSameAs(provider.GetRequiredService<IOrganizationGrantClient>());
    }

    // ── The asset types of an order's source (XD01-566) ─────────────────────────

    private const string AssetTypesJson = """[ { "id": "00000000-0000-0000-0000-000000000004", "name": "Poste", "roles": [ "occupiable-support" ] } ]""";

    [Fact]
    public async Task TheSourceAssetTypeReader_ReadsTheKernelFromItsRoot_AndASiloThroughTheGateway_AsTheServiceCaller_CachedPerSource()
    {
        var kernel = new RecordingKernelHandler(_ => RecordingKernelHandler.Json(HttpStatusCode.OK, AssetTypesJson));
        var gateway = new RecordingKernelHandler(_ => RecordingKernelHandler.Json(HttpStatusCode.OK, AssetTypesJson));
        var services = new ServiceCollection();
        services.AddSingleton<IServiceAuthTokenProvider, FakeServiceAuthTokenProvider>();
        services.AddKernelServiceCallerClients("http://geoassets-server:8080", "http://geoassets-gateway:8080");
        services.AddHttpClient(KernelClientServiceExtensions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => kernel);
        services.AddHttpClient(KernelClientServiceExtensions.GatewayHttpClientName).ConfigurePrimaryHttpMessageHandler(() => gateway);
        using var provider = services.BuildServiceProvider();

        for (var i = 0; i < 2; i++)
        {
            (await provider.GetRequiredService<ISourceAssetTypeReader>().GetAssetTypesAsync(null, CancellationToken.None)).Should().ContainSingle();
            (await provider.GetRequiredService<ISourceAssetTypeReader>().GetAssetTypesAsync("cemar.local", CancellationToken.None)).Should().ContainSingle();
        }

        var toKernel = kernel.Requests.Should().ContainSingle("the second read is the cache's").Subject;
        toKernel.Original.Should().Be("http://geoassets-server:8080/api/geoassets/asset-types");
        toKernel.Authorization.Should().StartWith("Bearer service-token-");
        var toSilo = gateway.Requests.Should().ContainSingle().Subject;
        toSilo.Original.Should().Be("http://geoassets-gateway:8080/api/geoassets/asset-types");
        toSilo.Headers.GetValueOrDefault("X-Tenant-Domain").Should().Be("cemar.local");
        provider.GetRequiredService<SourceAssetTypeCache>().Should().BeSameAs(provider.GetRequiredService<SourceAssetTypeCache>());
    }

    [Fact]
    public void TheNamedClient_IsTheOneEveryClientShares()
    {
        KernelClientServiceExtensions.HttpClientName.Should().Be("GeoAssetsKernel:service-caller");
    }
}
