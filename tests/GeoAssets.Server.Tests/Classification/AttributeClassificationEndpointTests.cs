using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Provider.PostgreSQL.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace GeoAssets.Server.Tests.Classification;

/// <summary>
/// XD01-502 — <c>POST /api/geoassets/asset-types/{assetTypeId}/classify</c> through the real route
/// (<see cref="GeoAssetsRestApiExtensions.MapGeoAssetsApi"/>) and the <c>features:read</c> policy bridge, over a scripted
/// <see cref="IAttributeClassificationQuery"/>: the classification answered as compact JSON; <c>400
/// classification.invalid-request</c> for a body that is not a request (no <c>defect</c>) and for a request
/// <see cref="AttributeClassificationRequest.FindDefect"/> refuses (with its <c>defect</c>), the port never asked;
/// <c>400 classification.non-numeric</c> with the counts; <c>504 classification.timeout</c>; <c>501
/// classification.unavailable</c> on a host without the port, before the body is read; 401/403 without a caller or
/// <c>features:read</c>; and a caller that went away answered nothing.
/// </summary>
public sealed class AttributeClassificationEndpointTests : IAsyncDisposable
{
    private const string AssetType = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string AuthenticatedHeader = "X-Test-Authenticated";
    private const string DenyHeader = "X-Test-Deny";

    private readonly ScriptedClassificationQuery _query = new();
    private IHost? _host;

    public async ValueTask DisposeAsync()
    {
        if (_host is null) return;
        await _host.StopAsync();
        _host.Dispose();
    }

    private async Task<HttpClient> ClientAsync(bool withPort = true, bool authenticated = true, bool featuresRead = true)
    {
        _host = await new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddHttpContextAccessor();
                    services.AddAuthentication("Test")
                        .AddScheme<AuthenticationSchemeOptions, NoOpAuthenticationHandler>("Test", _ => { });
                    services.AddAuthorization();
                    services.AddGeoAuthorizationPolicyBridge();
                    services.AddScoped<IGeoAuthorizationService, HeaderAuthorization>();
                    services.AddSingleton<IOrganizationGrantRepository, NeverCalledOrganizationGrantRepository>();
                    services.AddSingleton<IAssetProvider>(new TestAssetProvider());
                    services.AddSingleton<IDbContextFactory<GeoAssetsDbContext>, NeverCalledDbContextFactory>();
                    services.AddScoped<IAssetRenderQuery>(sp => new AssetProviderRenderQuery(sp.GetRequiredService<IAssetProvider>()));
                    if (withPort) services.AddSingleton<IAttributeClassificationQuery>(_query);
                });
                webHost.Configure(app =>
                {
                    app.Use(async (ctx, next) =>
                    {
                        if (ctx.Request.Headers.ContainsKey(AuthenticatedHeader))
                            ctx.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "reader")], "TestScheme"));
                        await next();
                    });
                    app.UseRouting();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapGeoAssetsApi());
                });
            })
            .StartAsync();

        var client = _host.GetTestServer().CreateClient();
        if (authenticated) client.DefaultRequestHeaders.Add(AuthenticatedHeader, "1");
        if (!featuresRead) client.DefaultRequestHeaders.Add(DenyHeader, "1");
        return client;
    }

    private static Uri Route(string assetTypeId = AssetType) => new($"/api/geoassets/asset-types/{assetTypeId}/classify", UriKind.Relative);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string body, string assetTypeId = AssetType)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.PostAsync(Route(assetTypeId), content);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, body);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = JsonDocument.Parse(body).RootElement.Clone();
        problem.GetProperty("code").GetString().Should().Be(code);
        problem.GetProperty("status").GetInt32().Should().Be((int)status);
        return problem;
    }

    // ── 200 ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AValidRequest_IsAnsweredWithTheClassification_AsCompactJson()
    {
        _query.Answer = (assetTypeId, request) => new AttributeClassification(
            assetTypeId, request.Field, request.Method, 9, false,
            [AttributeClass.Range(0, 5, 4), AttributeClass.Range(5, 10, 5)]);
        using var client = await ClientAsync();

        using var response = await PostAsync(client, """{"field":"height","method":"equalInterval","classes":2,"maxCategories":7}""");

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        body.Should().Be(
            $$"""{"assetTypeId":"{{AssetType}}","field":"height","method":"equalInterval","totalCount":9,"truncated":false,"classes":[{"min":0,"max":5,"count":4},{"min":5,"max":10,"count":5}]}""");
        _query.Calls.Should().ContainSingle().Which.Should().Be(
            (AssetType, new AttributeClassificationRequest("height", AttributeClassificationMethod.EqualInterval, 2, 7)));
    }

    [Fact]
    public async Task UniqueValues_AreAnsweredWithValueClasses_WithoutRangeMembers()
    {
        _query.Answer = (assetTypeId, request) => new AttributeClassification(
            assetTypeId, request.Field, request.Method, 3, true, [AttributeClass.Category("on", 3)]);
        using var client = await ClientAsync();

        using var response = await PostAsync(client, """{"field":"status","method":"uniqueValues"}""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("method").GetString().Should().Be("uniqueValues");
        json.RootElement.GetProperty("truncated").GetBoolean().Should().BeTrue();
        var only = json.RootElement.GetProperty("classes")[0];
        only.GetProperty("value").GetString().Should().Be("on");
        only.TryGetProperty("min", out _).Should().BeFalse();
        only.TryGetProperty("max", out _).Should().BeFalse();
        _query.Calls.Single().Request.Should().Be(new AttributeClassificationRequest("status", AttributeClassificationMethod.UniqueValues));
    }

    // ── 400 classification.invalid-request ───────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("""{"method":"uniqueValues"}""")]
    [InlineData("""{"field":"status"}""")]
    [InlineData("""{"field":"status","method":"jenks"}""")]
    [InlineData("""{"field":"status","method":"quantiles","classes":"five"}""")]
    public async Task ABodyThatIsNotARequest_Is400InvalidRequest_WithoutADefect(string body)
    {
        using var client = await ClientAsync();

        using var response = await PostAsync(client, body);

        var problem = await ProblemAsync(response, HttpStatusCode.BadRequest, AttributeClassificationRequests.InvalidRequestProblemCode);
        problem.TryGetProperty("defect", out _).Should().BeFalse();
        _query.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"field":"a'b","method":"uniqueValues"}""", "InvalidFieldCharacters")]
    [InlineData("""{"field":" status","method":"uniqueValues"}""", "InvalidFieldCharacters")]
    [InlineData("""{"field":null,"method":"uniqueValues"}""", "MissingField")]
    [InlineData("""{"field":"","method":"uniqueValues"}""", "MissingField")]
    [InlineData("""{"field":"status","method":7}""", "UnknownMethod")]
    [InlineData("""{"field":"status","method":"quantiles","classes":1}""", "ClassesOutOfRange")]
    [InlineData("""{"field":"status","method":"equalInterval","classes":21}""", "ClassesOutOfRange")]
    [InlineData("""{"field":"status","method":"uniqueValues","maxCategories":101}""", "MaxCategoriesOutOfRange")]
    [InlineData("""{"field":"status","method":"uniqueValues","maxCategories":0}""", "MaxCategoriesOutOfRange")]
    public async Task ARequestWithADefect_Is400InvalidRequest_NamingTheDefect(string body, string defect)
    {
        using var client = await ClientAsync();

        using var response = await PostAsync(client, body);

        var problem = await ProblemAsync(response, HttpStatusCode.BadRequest, AttributeClassificationRequests.InvalidRequestProblemCode);
        problem.GetProperty("defect").GetString().Should().Be(defect);
        _query.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAssetTypeIdLongerThanTheLimit_Is400InvalidAssetTypeId()
    {
        using var client = await ClientAsync();

        using var response = await PostAsync(client, """{"field":"status","method":"uniqueValues"}""", new string('a', 37));

        var problem = await ProblemAsync(response, HttpStatusCode.BadRequest, AttributeClassificationRequests.InvalidRequestProblemCode);
        problem.GetProperty("defect").GetString().Should().Be(nameof(AttributeClassificationRequestDefect.InvalidAssetTypeId));
        _query.Calls.Should().BeEmpty();
    }

    // ── 400 classification.non-numeric, 504, 501 ─────────────────────────────

    [Fact]
    public async Task ANumericMethodOverValuesThatAreNotNumbers_Is400NonNumeric_WithTheCounts()
    {
        _query.Failure = new NonNumericAttributeException(AssetType, "height", 2, 5);
        using var client = await ClientAsync();

        using var response = await PostAsync(client, """{"field":"height","method":"quantiles"}""");

        var problem = await ProblemAsync(response, HttpStatusCode.BadRequest, AttributeClassificationRequests.NonNumericProblemCode);
        problem.GetProperty("field").GetString().Should().Be("height");
        problem.GetProperty("nonNumericCount").GetInt64().Should().Be(2);
        problem.GetProperty("totalCount").GetInt64().Should().Be(5);
        problem.GetProperty("detail").GetString().Should().Contain("2 of its 5 values");
    }

    [Fact]
    public async Task AReadPastTheStoresTimeLimit_Is504Timeout()
    {
        _query.Failure = new TimeoutException("An attribute classification ran past its 60 s timeout.");
        using var client = await ClientAsync();

        using var response = await PostAsync(client, """{"field":"height","method":"equalInterval"}""");

        var problem = await ProblemAsync(response, HttpStatusCode.GatewayTimeout, AttributeClassificationRequests.TimeoutProblemCode);
        problem.GetProperty("detail").GetString().Should().Contain("60 s");
    }

    [Theory]
    [InlineData("""{"field":"height","method":"equalInterval"}""")]
    [InlineData("{")]
    [InlineData("""{"field":"a'b","method":"uniqueValues"}""")]
    public async Task AHostWithoutAClassificationStore_Is501Unavailable_WhateverTheBody(string body)
    {
        using var client = await ClientAsync(withPort: false);

        using var response = await PostAsync(client, body);

        await ProblemAsync(response, HttpStatusCode.NotImplemented, AttributeClassificationRequests.UnavailableProblemCode);
    }

    // ── Authorization ─────────────────────────────────────────────────────────

    [Fact]
    public async Task WithoutACaller_Is401_AndTheStoreIsNeverAsked()
    {
        using var client = await ClientAsync(authenticated: false);

        using var response = await PostAsync(client, """{"field":"status","method":"uniqueValues"}""");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _query.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutFeaturesRead_Is403_AndTheStoreIsNeverAsked()
    {
        using var client = await ClientAsync(featuresRead: false);

        using var response = await PostAsync(client, """{"field":"status","method":"uniqueValues"}""");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _query.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task OnlyPostIsMapped()
    {
        using var client = await ClientAsync();

        using var response = await client.GetAsync(Route());

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
    }

    // ── A caller that went away (the handler itself) ─────────────────────────

    [Fact]
    public async Task ACallerThatWentAwayDuringTheRead_IsAnsweredNothing()
    {
        using var aborted = new CancellationTokenSource();
        _query.OnCall = async () =>
        {
            await aborted.CancelAsync();
            throw new OperationCanceledException(aborted.Token);
        };
        var context = HandlerContext("""{"field":"status","method":"uniqueValues"}""", withPort: true, aborted.Token);

        var result = await AttributeClassificationRequests.ClassifyAsync(context, AssetType, GeoJsonSerializer.CompactOptions);

        result.Should().BeOfType<EmptyHttpResult>();
    }

    [Fact]
    public Task ACancellationThatIsNotTheCallers_IsNotSwallowed()
    {
        _query.Failure = new OperationCanceledException("not the request's");
        var context = HandlerContext("""{"field":"status","method":"uniqueValues"}""", withPort: true, CancellationToken.None);

        var act = () => AttributeClassificationRequests.ClassifyAsync(context, AssetType, GeoJsonSerializer.CompactOptions);

        return act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task TheHandler_RefusesNullArguments()
    {
        var context = HandlerContext("{}", withPort: true, CancellationToken.None);

        var noContext = () => AttributeClassificationRequests.ClassifyAsync(null!, AssetType, GeoJsonSerializer.CompactOptions);
        var noOptions = () => AttributeClassificationRequests.ClassifyAsync(context, AssetType, null!);

        await noContext.Should().ThrowAsync<ArgumentNullException>();
        await noOptions.Should().ThrowAsync<ArgumentNullException>();
    }

    private DefaultHttpContext HandlerContext(string body, bool withPort, CancellationToken aborted)
    {
        var services = new ServiceCollection();
        if (withPort) services.AddSingleton<IAttributeClassificationQuery>(_query);
        return new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            RequestAborted = aborted,
            Request = { Body = new MemoryStream(Encoding.UTF8.GetBytes(body)), ContentType = "application/json" },
        };
    }

    // ── Doubles ───────────────────────────────────────────────────────────────

    private sealed class ScriptedClassificationQuery : IAttributeClassificationQuery
    {
        public List<(string AssetTypeId, AttributeClassificationRequest Request)> Calls { get; } = [];

        public Func<string, AttributeClassificationRequest, AttributeClassification>? Answer { get; set; }

        public Exception? Failure { get; set; }

        public Func<Task>? OnCall { get; set; }

        public async Task<AttributeClassification> ClassifyAsync(string assetTypeId, AttributeClassificationRequest request, CancellationToken ct)
        {
            Calls.Add((assetTypeId, request));
            if (OnCall is not null) await OnCall();
            if (Failure is not null) throw Failure;
            return Answer is null
                ? new AttributeClassification(assetTypeId, request.Field, request.Method, 0, false, [])
                : Answer(assetTypeId, request);
        }
    }

    private sealed class HeaderAuthorization(IHttpContextAccessor accessor) : IGeoAuthorizationService
    {
        public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) =>
            Task.FromResult(string.Equals(permissionCode, "features:read", StringComparison.Ordinal)
                && accessor.HttpContext?.Request.Headers.ContainsKey(DenyHeader) == false);

        public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
