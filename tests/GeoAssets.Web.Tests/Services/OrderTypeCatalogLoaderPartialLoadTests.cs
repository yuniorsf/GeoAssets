using System.Net;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using GeoAssets.Core.Services;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Web.Services;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rest;
using GeoAssets.Workflow.Targets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Web.Tests.Services;

/// <summary>
/// XD01-578 — <see cref="OrderTypeCatalogLoader"/> over the Web's descriptor-routed client
/// (<see cref="WorkflowRestServiceExtensions.AddDescriptorRoutedWorkflowRest"/>): with NeutralOperator failing behind the
/// gateway, the kernel's order types still load, the catalog stays <see cref="OrderTypeCatalogStatus.Unavailable"/> naming
/// <c>neutral-operator</c> as the source whose types are missing, and it is retried until NeutralOperator answers.
/// </summary>
public sealed class OrderTypeCatalogLoaderPartialLoadTests : IDisposable
{
    private const string Gateway = "https://gateway.test";
    private const string KernelType = "kernel-survey";
    private const string PoleWork = "shared-use-pole-work";

    private readonly FakeTimeProvider _clock = new();
    private readonly GatewayHandler _gateway = new();
    private readonly ServiceProvider _provider;
    private readonly OrderTypeRegistry _registry;

    public OrderTypeCatalogLoaderPartialLoadTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddHttpClient("GeoAssetsServer").ConfigurePrimaryHttpMessageHandler(() => _gateway);
        services.AddDescriptorRoutedWorkflowRest($"{Gateway}/api/workflow");
        services.AddOrderTypeRegistry();
        _provider = services.BuildServiceProvider();
        _registry = _provider.GetRequiredService<OrderTypeRegistry>();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _gateway.Dispose();
    }

    /// <summary>The gateway: the kernel's registry and order types, and NeutralOperator's order types answered with <see cref="NeutralOperator"/>.</summary>
    private sealed class GatewayHandler : HttpMessageHandler
    {
        private int _neutralOperatorCalls;

        public HttpStatusCode NeutralOperator { get; set; } = HttpStatusCode.OK;

        public HttpStatusCode Kernel { get; set; } = HttpStatusCode.OK;

        public int NeutralOperatorCalls => Volatile.Read(ref _neutralOperatorCalls);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(path switch
            {
                "/api/registry/order-types" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $$"""[ { "verticalId": "neutral-operator", "orderTypeId": "{{PoleWork}}", "apiBaseRoute": "/api/v/neutral-operator/workflow/service-orders" } ]""",
                        Encoding.UTF8,
                        "application/json"),
                },
                "/api/workflow/order-types" => Answer(Kernel, new OrderType { Id = KernelType, DisplayName = "Kernel survey" }),
                "/api/v/neutral-operator/workflow/order-types" => CountedNeutralOperator(),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });
        }

        private HttpResponseMessage CountedNeutralOperator()
        {
            Interlocked.Increment(ref _neutralOperatorCalls);
            return Answer(NeutralOperator, new OrderType
            {
                Id = PoleWork,
                DisplayName = "Shared-use pole work",
                TargetPolicy = new OrderTargetPolicy { TargetAssetTypeIds = ["pole"] },
            });
        }

        private static HttpResponseMessage Answer(HttpStatusCode status, OrderType type) => status == HttpStatusCode.OK
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { type }, options: GeoJsonSerializer.Options) }
            : new HttpResponseMessage(status);
    }

    private OrderTypeCatalogLoader Sut() => new(
        _registry,
        _provider.GetRequiredService<IOrderTypeRepository>(),
        _clock,
        NullLogger<OrderTypeCatalogLoader>.Instance,
        _provider.GetRequiredService<IWorkflowSourceAvailability>());

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        condition().Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task NeutralOperatorFailing_LoadsTheKernelsTypes_AndNamesNeutralOperator(HttpStatusCode status)
    {
        _gateway.NeutralOperator = status;
        using var sut = Sut();

        await sut.LoadAtStartupAsync();

        _registry.Find(KernelType).Should().NotBeNull("the kernel's types load although NeutralOperator fails");
        _registry.Find(PoleWork).Should().BeNull();
        sut.Status.Should().Be(OrderTypeCatalogStatus.Unavailable);
        sut.UnavailableSources.Should().Equal("neutral-operator");
        sut.ConsecutiveFailures.Should().Be(1);
    }

    [Fact]
    public async Task APartialLoad_IsRetriedOnTheClock_UntilNeutralOperatorAnswers()
    {
        _gateway.NeutralOperator = HttpStatusCode.BadGateway;
        using var sut = Sut();
        var changes = 0;
        sut.StatusChanged += () => Interlocked.Increment(ref changes);
        await sut.LoadAtStartupAsync();

        _clock.Advance(OrderTypeCatalogLoader.FirstRetryDelay);
        await WaitForAsync(() => sut.ConsecutiveFailures == 2);
        _gateway.NeutralOperatorCalls.Should().Be(2);

        _gateway.NeutralOperator = HttpStatusCode.OK;
        _clock.Advance(OrderTypeCatalogLoader.RetryDelay(2));
        await WaitForAsync(() => sut.IsLoaded);

        _registry.Find(PoleWork).Should().NotBeNull();
        sut.UnavailableSources.Should().BeEmpty();
        changes.Should().Be(2, "Unavailable once (the same missing source again changes nothing), then Loaded");
    }

    [Fact]
    public async Task APartialLoad_LoadsOnDemand_OnceNeutralOperatorIsBack()
    {
        _gateway.NeutralOperator = HttpStatusCode.BadGateway;
        using var sut = Sut();
        await sut.LoadAtStartupAsync();

        _gateway.NeutralOperator = HttpStatusCode.OK;
        await sut.EnsureLoadedAsync(CancellationToken.None);

        sut.Status.Should().Be(OrderTypeCatalogStatus.Loaded);
        _registry.Find(PoleWork).Should().NotBeNull();
        _registry.Find(KernelType).Should().NotBeNull();
    }

    [Fact]
    public async Task EverySourceFailing_OffersOnlyTheDefaults_AndNamesNone()
    {
        _gateway.Kernel = HttpStatusCode.BadGateway;
        _gateway.NeutralOperator = HttpStatusCode.BadGateway;
        using var sut = Sut();

        await sut.LoadAtStartupAsync();

        sut.Status.Should().Be(OrderTypeCatalogStatus.Unavailable);
        sut.UnavailableSources.Should().BeEmpty("no source answered: the notice says only the built-in types are offered");
        _registry.Find(KernelType).Should().BeNull();
        _registry.Find(PoleWork).Should().BeNull();
    }

    [Fact]
    public async Task EverySourceAnswering_IsLoaded()
    {
        using var sut = Sut();

        await sut.LoadAtStartupAsync();

        sut.Status.Should().Be(OrderTypeCatalogStatus.Loaded);
        sut.UnavailableSources.Should().BeEmpty();
        _registry.Find(PoleWork).Should().NotBeNull();
    }
}
