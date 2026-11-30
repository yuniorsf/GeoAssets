using System.Net;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Providers;
using Xunit;

namespace GeoAssets.Provider.Rest.Tests;

/// <summary>
/// XD01-494 — a silo entry's write access: read from the silo's <c>GET features/write-access</c> (XD01-493) when the entry
/// connects, with the silo's header; anything but a 200 carrying it — an error status, a body that isn't it, an unreachable
/// silo — is <see cref="SiloFeatureWriteAccess.None"/>. It decides whether the entry edits at all: a silo declares
/// <see cref="RestAssetProvider.SiloCapabilities"/>, plus <see cref="ProviderRenderCapabilities.InteractiveEditing"/> when
/// Edit or Delete is granted, never <see cref="ProviderRenderCapabilities.VectorImport"/>. The kernel's entry never asks.
/// </summary>
public sealed class RestAssetProviderSiloWriteAccessTests
{
    private static readonly FeatureWriteAccess All = new(true, null);

    [Fact]
    public async Task ASilosEntry_ReadsItsWriteAccessAtConnect_WithTheSilosHeader()
    {
        var server = new RoutedRestServer().WithFullWriteAccess();

        var provider = await server.ConnectAsync();

        var read = server.Sent.Should().ContainSingle(r => r.Key == "GET features/write-access").Subject;
        read.TenantDomain.Should().Be(RoutedRestServer.Silo);
        provider.WriteAccess.Should().Be(new SiloFeatureWriteAccess(All, All));
    }

    [Fact]
    public async Task AScopedGrant_IsKeptAsTheSiloAnswered()
    {
        var access = new SiloFeatureWriteAccess(new FeatureWriteAccess(true, ["s1", "s2"]), new FeatureWriteAccess(false, null));
        var server = new RoutedRestServer().WithWriteAccess(access);

        var provider = await server.ConnectAsync();

        provider.WriteAccess.Edit.Granted.Should().BeTrue();
        provider.WriteAccess.Edit.ScopeIds.Should().Equal("s1", "s2");
        provider.WriteAccess.Delete.Should().Be(FeatureWriteAccess.None);
        ((ISiloWriteAccessSource)provider).WriteAccess.Edit.Covers("s2").Should().BeTrue();
        provider.WriteAccess.Edit.Covers("s3").Should().BeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, null)]
    [InlineData(HttpStatusCode.Forbidden, null)]
    [InlineData(HttpStatusCode.Unauthorized, null)]
    [InlineData(HttpStatusCode.InternalServerError, null)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null)]
    [InlineData(HttpStatusCode.OK, "{ not json")]
    [InlineData(HttpStatusCode.OK, "[]")]
    [InlineData(HttpStatusCode.OK, "null")]
    public async Task AnythingButAnAnswer_IsNoAccess(HttpStatusCode status, string? body)
    {
        var server = new RoutedRestServer().On("GET features/write-access", status, body);

        var provider = await server.ConnectAsync();

        provider.WriteAccess.Should().Be(SiloFeatureWriteAccess.None);
        provider.GetRenderCapabilities().Should().Be(RestAssetProvider.SiloCapabilities);
    }

    [Fact]
    public async Task AnUnreachableSilo_IsNoAccess_AndTheEntryStillConnects()
    {
        var server = new RoutedRestServer().On("GET features/write-access",
            (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("connection refused")));

        var provider = await server.ConnectAsync();

        provider.WriteAccess.Should().Be(SiloFeatureWriteAccess.None);
        provider.GetRenderCapabilities().Should().Be(RestAssetProvider.SiloCapabilities);
    }

    [Fact]
    public async Task NoAccess_IsTheReadOnlySiloCapabilities()
    {
        var provider = await new RoutedRestServer().ConnectAsync();

        provider.GetRenderCapabilities().Should().Be(RestAssetProvider.SiloCapabilities);
        provider.GetRenderCapabilities().HasFlag(ProviderRenderCapabilities.InteractiveEditing).Should().BeFalse();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task EditOrDelete_AddsInteractiveEditing_ButNeverVectorImport(bool edit, bool delete)
    {
        var server = new RoutedRestServer().WithWriteAccess(new SiloFeatureWriteAccess(
            edit ? new FeatureWriteAccess(true, ["s1"]) : FeatureWriteAccess.None,
            delete ? All : FeatureWriteAccess.None));

        var provider = await server.ConnectAsync();

        provider.GetRenderCapabilities().Should().Be(RestAssetProvider.SiloCapabilities | ProviderRenderCapabilities.InteractiveEditing);
        provider.GetRenderCapabilities().HasFlag(ProviderRenderCapabilities.VectorImport).Should().BeFalse();
        provider.GetRenderCapabilities().HasFlag(ProviderRenderCapabilities.HybridLod).Should().BeTrue();
    }

    [Fact]
    public async Task RefreshWriteAccess_ReadsItAgain_AndTheCapabilitiesFollow()
    {
        var granted = false;
        var server = new RoutedRestServer().On("GET features/write-access", () => granted
            ? RoutedRestServer.Json(new SiloFeatureWriteAccess(All, All))
            : RoutedRestServer.Respond(HttpStatusCode.Forbidden));
        var provider = await server.ConnectAsync();
        provider.GetRenderCapabilities().HasFlag(ProviderRenderCapabilities.InteractiveEditing).Should().BeFalse();

        granted = true;
        var refreshed = await provider.RefreshWriteAccessAsync();

        refreshed.Should().Be(new SiloFeatureWriteAccess(All, All));
        provider.WriteAccess.Should().Be(refreshed);
        provider.GetRenderCapabilities().HasFlag(ProviderRenderCapabilities.InteractiveEditing).Should().BeTrue();
        server.Keys.Count(k => string.Equals(k, "GET features/write-access", StringComparison.Ordinal)).Should().Be(2);
    }

    [Fact]
    public async Task TheKernelsEntry_NeverAsks_AndKeepsItsCapabilities()
    {
        var server = new RoutedRestServer().WithFullWriteAccess();

        var provider = await server.ConnectAsync(tenantDomain: null);
        var refreshed = await provider.RefreshWriteAccessAsync();

        server.Keys.Should().NotContain("GET features/write-access");
        refreshed.Should().Be(SiloFeatureWriteAccess.None);
        provider.WriteAccess.Should().Be(SiloFeatureWriteAccess.None);
        provider.GetRenderCapabilities().Should().Be(RestAssetProvider.Capabilities);
    }
}
