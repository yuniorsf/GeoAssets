using System.Net;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using Xunit;

namespace GeoAssets.Provider.Rest.Tests;

/// <summary>
/// XD01-494 — <see cref="IRemoteFeatureReader.GetByIdAsync"/>: one feature read whole from the entry's server,
/// <c>GET features/{escaped id}</c> on the entry's client (a silo's carries its header). A 200 is kept — the synchronous
/// <see cref="IAssetProvider.GetById"/> answers it afterwards — without raising any feature event (it is not a change of the
/// collection); a 404 forgets it and answers null; any other failure (an error status, an unreachable server, a body that
/// isn't a feature) answers the copy held here, else null.
/// </summary>
public sealed class RestAssetProviderGetByIdAsyncTests
{
    private static GeoFeature Pole(string id, string name) =>
        new() { Id = id, Geometry = new GeoPoint(-38.5, -12.9), Properties = { Name = name, CustomAttributes = { ["scopeId"] = "s1" } } };

    [Fact]
    public async Task ASilosEntry_ReadsTheFeatureById_WithTheSilosHeader_AndKeepsIt()
    {
        var server = new RoutedRestServer().OnJson("GET features/p1", Pole("p1", "Pole 1"));
        var provider = await server.ConnectAsync();
        provider.AsSync().GetById("p1").Should().BeNull("a silo's entry holds no features until one is read");

        var feature = await provider.GetByIdAsync("p1");

        feature.Should().NotBeNull();
        feature!.Properties.Name.Should().Be("Pole 1");
        feature.Properties.CustomAttributes.Should().Contain("scopeId", "s1");
        server.Sent.Should().ContainSingle(r => r.Key == "GET features/p1").Which.TenantDomain.Should().Be(RoutedRestServer.Silo);
        provider.AsSync().GetById("p1").Should().BeSameAs(feature);
        provider.GetAll().Should().BeEmpty("a feature read by id is not part of the collection");
    }

    [Fact]
    public async Task TheId_IsEscapedInThePath()
    {
        var server = new RoutedRestServer().OnJson("GET features/a%2Fb%20c", Pole("a/b c", "Odd"));
        var provider = await server.ConnectAsync();

        var feature = await provider.GetByIdAsync("a/b c");

        feature!.Properties.Name.Should().Be("Odd");
        server.Keys.Should().Contain("GET features/a%2Fb%20c");
        provider.AsSync().GetById("a/b c").Should().BeSameAs(feature);
    }

    [Fact]
    public async Task AReadById_RaisesNoFeatureEvent()
    {
        var server = new RoutedRestServer().OnJson("GET features/p1", Pole("p1", "Pole 1"));
        var provider = await server.ConnectAsync();
        var log = new FeatureEventLog(provider);

        await provider.GetByIdAsync("p1");
        await provider.GetByIdAsync("p1");

        log.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task TheKernelsEntry_ReadsById_WithoutTheHeader_AndItsCatalogCopyStaysWhatGetByIdAnswers()
    {
        var server = new RoutedRestServer()
            .OnJson("GET features", new[] { Pole("p1", "Catalog") })
            .OnJson("GET features/p1", Pole("p1", "Server"));
        var provider = await server.ConnectAsync(tenantDomain: null);
        var log = new FeatureEventLog(provider);

        var feature = await provider.GetByIdAsync("p1");

        feature!.Properties.Name.Should().Be("Server");
        server.Sent.Should().ContainSingle(r => r.Key == "GET features/p1").Which.TenantDomain.Should().BeNull();
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Catalog");
        log.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task NotFound_AnswersNull_AndForgetsTheFeatureReadBefore()
    {
        var gone = false;
        var server = new RoutedRestServer().On("GET features/p1", () => gone
            ? RoutedRestServer.Respond(HttpStatusCode.NotFound)
            : RoutedRestServer.Json(Pole("p1", "Pole 1")));
        var provider = await server.ConnectAsync();
        (await provider.GetByIdAsync("p1")).Should().NotBeNull();

        gone = true;
        var feature = await provider.GetByIdAsync("p1");

        feature.Should().BeNull();
        provider.AsSync().GetById("p1").Should().BeNull();
    }

    [Fact]
    public async Task NotFound_ForAFeatureNeverRead_AnswersNull()
    {
        var provider = await new RoutedRestServer().ConnectAsync();

        (await provider.GetByIdAsync("missing")).Should().BeNull();
        provider.AsSync().GetById("missing").Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, null)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null)]
    [InlineData(HttpStatusCode.Forbidden, null)]
    [InlineData(HttpStatusCode.OK, "{ not json")]
    [InlineData(HttpStatusCode.OK, "null")]
    public async Task AFailure_AnswersTheCopyHeldHere(HttpStatusCode status, string? body)
    {
        var failing = false;
        var server = new RoutedRestServer().On("GET features/p1", () => failing
            ? RoutedRestServer.Respond(status, body)
            : RoutedRestServer.Json(Pole("p1", "Pole 1")));
        var provider = await server.ConnectAsync();
        var held = await provider.GetByIdAsync("p1");

        failing = true;
        var feature = await provider.GetByIdAsync("p1");

        feature.Should().BeSameAs(held);
        provider.AsSync().GetById("p1").Should().BeSameAs(held);
    }

    [Fact]
    public async Task AnUnreachableServer_AnswersTheCopyHeldHere()
    {
        var failing = false;
        var server = new RoutedRestServer().On("GET features/p1", (_, _) => failing
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("connection refused"))
            : Task.FromResult(RoutedRestServer.Json(Pole("p1", "Pole 1"))));
        var provider = await server.ConnectAsync();
        var held = await provider.GetByIdAsync("p1");

        failing = true;
        var feature = await provider.GetByIdAsync("p1");

        feature.Should().BeSameAs(held);
    }

    [Fact]
    public async Task AFailure_ForAFeatureNotHeld_AnswersNull()
    {
        var server = new RoutedRestServer()
            .On("GET features/p1", HttpStatusCode.InternalServerError)
            .On("GET features/p2", (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("connection refused")));
        var provider = await server.ConnectAsync();

        (await provider.GetByIdAsync("p1")).Should().BeNull();
        (await provider.GetByIdAsync("p2")).Should().BeNull();
    }

    [Fact]
    public async Task TheKernelsCatalogCopy_IsAnsweredWhenTheServerFails()
    {
        var server = new RoutedRestServer()
            .OnJson("GET features", new[] { Pole("p1", "Catalog") })
            .On("GET features/p1", HttpStatusCode.InternalServerError);
        var provider = await server.ConnectAsync(tenantDomain: null);

        var feature = await provider.GetByIdAsync("p1");

        feature!.Properties.Name.Should().Be("Catalog");
    }

    [Fact]
    public async Task TheCallersCancellation_IsNotSwallowed()
    {
        var server = new RoutedRestServer().On("GET features/p1", async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return RoutedRestServer.Respond(HttpStatusCode.OK);
        });
        var provider = await server.ConnectAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var read = () => provider.GetByIdAsync("p1", cts.Token);

        await read.Should().ThrowAsync<OperationCanceledException>();
    }
}
