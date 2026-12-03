using System.Net;
using FluentAssertions;
using GeoAssets.Core.Providers;
using GeoAssets.Workflow.Targets;
using Xunit;

namespace GeoAssets.Workflow.Rest.Tests;

/// <summary>
/// <see cref="RestSourceAssetTypeReader"/> (XD01-566): an order's source catalog is read where its ledger is — the kernel's root for
/// a kernel order, the gateway with the silo's <c>X-Tenant-Domain</c> for a silo order — as the service caller; every way the read
/// can fail but the caller's own cancellation is a <see cref="SourceAssetTypesUnavailableException"/>.
/// </summary>
public sealed class RestSourceAssetTypeReaderTests
{
    private const string Silo = "cemar.local";
    private const string PoleTypeId = "00000000-0000-0000-0000-000000000004";

    private const string AssetTypesJson = $$"""
        [ { "id": "{{PoleTypeId}}", "name": "Poste", "roles": [ "occupiable-support" ] },
          { "id": "00000000-0000-0000-0000-000000000001", "name": "Transformador" } ]
        """;

    private static RecordingKernelHandler Catalog() => new(_ => RecordingKernelHandler.Json(HttpStatusCode.OK, AssetTypesJson));

    private static RestSourceAssetTypeReader Sut(
        RecordingKernelHandler kernel, RecordingKernelHandler? gateway = null, FakeServiceAuthTokenProvider? tokens = null) => new(
        new HttpClient(kernel) { BaseAddress = new Uri("http://kernel.test/") },
        tokens,
        gateway is null ? null : new HttpClient(gateway) { BaseAddress = new Uri("http://gateway.test/") });

    [Fact]
    public async Task AKernelSource_IsReadFromTheKernelsRoot_WithNoTenantDomain_AsTheServiceCaller()
    {
        var kernel = Catalog();
        var gateway = Catalog();

        var types = await Sut(kernel, gateway, new FakeServiceAuthTokenProvider()).GetAssetTypesAsync(null, CancellationToken.None);

        gateway.Requests.Should().BeEmpty();
        var request = kernel.Requests.Should().ContainSingle().Subject;
        request.Method.Should().Be(HttpMethod.Get);
        request.Original.Should().Be("http://kernel.test/api/geoassets/asset-types");
        request.Headers.Should().NotContainKey(TenantDomain.Header);
        request.Authorization.Should().Be("Bearer service-token-1");
        types.Select(t => t.Id.ToString()).Should().Equal(PoleTypeId, "00000000-0000-0000-0000-000000000001");
        types[0].Roles.Should().Equal("occupiable-support");
        types[1].Roles.Should().BeEmpty();
    }

    [Fact]
    public async Task ASiloSource_IsReadThroughTheGateway_WithTheSilosTenantDomain_AndNeverFromTheKernel()
    {
        var kernel = Catalog();
        var gateway = Catalog();

        var types = await Sut(kernel, gateway, new FakeServiceAuthTokenProvider()).GetAssetTypesAsync(Silo, CancellationToken.None);

        kernel.Requests.Should().BeEmpty();
        var request = gateway.Requests.Should().ContainSingle().Subject;
        request.Original.Should().Be("http://gateway.test/api/geoassets/asset-types");
        request.Headers.GetValueOrDefault(TenantDomain.Header).Should().Be(Silo);
        request.Authorization.Should().Be("Bearer service-token-1");
        types.Should().HaveCount(2);
    }

    [Fact]
    public async Task WithoutATokenProvider_NoAuthorizationIsSent()
    {
        var kernel = Catalog();

        await Sut(kernel).GetAssetTypesAsync(null, CancellationToken.None);

        kernel.Requests.Single().Authorization.Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ANonSuccessAnswer_IsUnavailable_NamingTheSourceAndTheStatus(HttpStatusCode status)
    {
        var gateway = new RecordingKernelHandler(_ => RecordingKernelHandler.Problem(status, "kernel.unavailable"));

        var read = () => Sut(Catalog(), gateway).GetAssetTypesAsync(Silo, CancellationToken.None);

        var thrown = await read.Should().ThrowAsync<SourceAssetTypesUnavailableException>();
        thrown.Which.Message.Should().Contain($"'{Silo}'").And.Contain(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task AnUnreachableSource_IsUnavailable()
    {
        var kernel = new RecordingKernelHandler(_ => throw new HttpRequestException("connection refused"));

        var read = () => Sut(kernel).GetAssetTypesAsync(null, CancellationToken.None);

        (await read.Should().ThrowAsync<SourceAssetTypesUnavailableException>())
            .Which.InnerException.Should().BeOfType<HttpRequestException>();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{ \"id\": 1 }")]
    [InlineData("null")]
    public Task AnUnreadableAnswer_IsUnavailable(string body)
    {
        var kernel = new RecordingKernelHandler(_ => RecordingKernelHandler.Json(HttpStatusCode.OK, body));

        var read = () => Sut(kernel).GetAssetTypesAsync(null, CancellationToken.None);

        return read.Should().ThrowAsync<SourceAssetTypesUnavailableException>();
    }

    [Fact]
    public async Task ATimeOut_IsUnavailable()
    {
        var kernel = new RecordingKernelHandler(_ => throw new TaskCanceledException("The request timed out."));

        var read = () => Sut(kernel).GetAssetTypesAsync(null, CancellationToken.None);

        (await read.Should().ThrowAsync<SourceAssetTypesUnavailableException>()).Which.Message.Should().Contain("in time");
    }

    [Fact]
    public async Task TheCallersCancellation_IsHonoured_AndNotReportedAsUnavailable()
    {
        var kernel = Catalog();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var read = () => Sut(kernel).GetAssetTypesAsync(null, cts.Token);

        (await read.Should().ThrowAsync<OperationCanceledException>()).Which.Should().NotBeOfType<SourceAssetTypesUnavailableException>();
        kernel.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ASiloSource_OnAHostWithNoGateway_IsUnavailable_AndTheKernelIsNotAsked()
    {
        var kernel = Catalog();

        var read = () => Sut(kernel).GetAssetTypesAsync(Silo, CancellationToken.None);

        (await read.Should().ThrowAsync<SourceAssetTypesUnavailableException>()).Which.Message.Should().Contain("GeoCoreServer:GatewayBaseUrl");
        kernel.Requests.Should().BeEmpty();
    }

    [Fact]
    public Task ASourceThatIsNotATenantDomain_IsRefused()
    {
        var read = () => Sut(Catalog(), Catalog()).GetAssetTypesAsync("not a host", CancellationToken.None);

        return read.Should().ThrowAsync<ArgumentException>();
    }
}
