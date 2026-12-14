using System.Net;
using FluentAssertions;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Directory;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Workflow.Rest.Tests;

/// <summary>
/// XD01-682: <see cref="RestIdentityDisplayNameDirectory"/> asks the kernel's <c>POST api/identity/display-names</c> for a whole
/// response's names in one call, as the service principal; a kernel that refuses, fails or times out leaves the names unresolved
/// (<see cref="IdentityDisplayNames.Empty"/>) instead of failing the response — only the caller's own cancellation is thrown.
/// </summary>
public sealed class RestIdentityDisplayNameDirectoryTests
{
    private const string Ada = "a0a0a0a0-0000-4000-8000-000000000682";
    private static readonly Guid Coelba = new("c0c0c0c0-0000-4000-8000-000000000682");

    private static readonly IdentityDisplayNameRequest Request = new([Ada, "bss-webhook"], [Coelba]);

    private static string Answer => $$"""{ "users": { "{{Ada}}": "Ada Lovelace" }, "organizations": { "{{Coelba}}": "COELBA" } }""";

    private static RestIdentityDisplayNameDirectory Sut(RecordingKernelHandler handler, FakeServiceAuthTokenProvider? tokens = null) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://kernel.test/") }, tokens);

    private static RecordingKernelHandler Answers(HttpStatusCode status, string json) => new(_ => RecordingKernelHandler.Json(status, json));

    [Fact]
    public async Task PostsTheRequest_ToTheKernelsDisplayNamesRoute_AndReadsTheNames()
    {
        var handler = Answers(HttpStatusCode.OK, Answer);

        var names = await Sut(handler).ResolveAsync(Request, CancellationToken.None);

        var request = handler.Requests.Should().ContainSingle().Subject;
        request.Method.Should().Be(HttpMethod.Post);
        request.Original.Should().Be("http://kernel.test/api/identity/display-names");
        request.Json.GetProperty("userIds").EnumerateArray().Select(u => u.GetString()).Should().Equal(Ada, "bss-webhook");
        request.Json.GetProperty("organizationIds").EnumerateArray().Select(o => o.GetGuid()).Should().Equal(Coelba);
        names.UserName(Ada).Should().Be("Ada Lovelace");
        names.OrganizationName(Coelba).Should().Be("COELBA");
        names.UserName("bss-webhook").Should().BeNull();
    }

    [Fact]
    public async Task TheAnsweredUserIds_AreLookedUpIgnoringCase()
    {
        var names = await Sut(Answers(HttpStatusCode.OK, Answer)).ResolveAsync(Request, CancellationToken.None);

        names.UserName(Ada.ToUpperInvariant()).Should().Be("Ada Lovelace");
    }

    [Fact]
    public async Task SendsAFreshServiceTokenPerCall()
    {
        var handler = Answers(HttpStatusCode.OK, Answer);
        var tokens = new FakeServiceAuthTokenProvider();
        var sut = Sut(handler, tokens);

        await sut.ResolveAsync(Request, CancellationToken.None);
        await sut.ResolveAsync(Request, CancellationToken.None);

        handler.Requests.Select(r => r.Authorization).Should().Equal("Bearer service-token-1", "Bearer service-token-2");
    }

    [Fact]
    public async Task NothingToResolve_CallsNoKernel()
    {
        var handler = Answers(HttpStatusCode.OK, Answer);

        var names = await Sut(handler).ResolveAsync(new IdentityDisplayNameRequest([], []), CancellationToken.None);

        handler.Requests.Should().BeEmpty();
        names.Users.Should().BeEmpty();
        names.Organizations.Should().BeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task AKernelRefusalOrFailure_LeavesTheNamesUnresolved(HttpStatusCode status)
    {
        var handler = new RecordingKernelHandler(_ => RecordingKernelHandler.Problem(status, "display-names.too-many"));

        var names = await Sut(handler).ResolveAsync(Request, CancellationToken.None);

        names.Users.Should().BeEmpty();
        names.Organizations.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnreachableKernel_LeavesTheNamesUnresolved()
    {
        var handler = new RecordingKernelHandler(_ => throw new HttpRequestException("connection refused"));

        var names = await Sut(handler).ResolveAsync(Request, CancellationToken.None);

        names.Users.Should().BeEmpty();
        names.Organizations.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnreadableAnswer_LeavesTheNamesUnresolved()
    {
        var names = await Sut(Answers(HttpStatusCode.OK, "not json")).ResolveAsync(Request, CancellationToken.None);

        names.Users.Should().BeEmpty();
    }

    [Fact]
    public async Task AKernelThatTimesOut_LeavesTheNamesUnresolved()
    {
        using var http = new HttpClient(new HangingHandler()) { BaseAddress = new Uri("http://kernel.test/"), Timeout = TimeSpan.FromMilliseconds(50) };

        var names = await new RestIdentityDisplayNameDirectory(http).ResolveAsync(Request, CancellationToken.None);

        names.Users.Should().BeEmpty();
        names.Organizations.Should().BeEmpty();
    }

    [Fact]
    public async Task TheCallersOwnCancellation_IsThrown()
    {
        using var cancelled = new CancellationTokenSource();
        using var http = new HttpClient(new HangingHandler()) { BaseAddress = new Uri("http://kernel.test/") };
        var resolving = new RestIdentityDisplayNameDirectory(http).ResolveAsync(Request, cancelled.Token);

        await cancelled.CancelAsync();
        var act = () => resolving;

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void AddKernelServiceCallerClients_RegistersTheKernelsDirectory()
    {
        var services = new ServiceCollection();
        services.AddKernelServiceCallerClients("http://geoassets-server:8080");
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IIdentityDisplayNameDirectory>().Should().BeOfType<RestIdentityDisplayNameDirectory>();
    }

    [Fact]
    public async Task TheRegisteredDirectory_CallsTheKernelsRoot_WithTheServiceToken()
    {
        var handler = Answers(HttpStatusCode.OK, Answer);
        var services = new ServiceCollection();
        services.AddSingleton<IServiceAuthTokenProvider, FakeServiceAuthTokenProvider>();
        services.AddKernelServiceCallerClients("http://geoassets-server:8080/kernel");
        services.AddHttpClient(KernelClientServiceExtensions.DisplayNamesHttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var names = await scope.ServiceProvider.GetRequiredService<IIdentityDisplayNameDirectory>().ResolveAsync(Request, CancellationToken.None);

        var request = handler.Requests.Should().ContainSingle().Subject;
        request.Original.Should().Be("http://geoassets-server:8080/kernel/api/identity/display-names");
        request.Authorization.Should().Be("Bearer service-token-1");
        names.OrganizationName(Coelba).Should().Be("COELBA");
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
