using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using FluentAssertions;
using GeoAssets.Core.Services;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Web.Services;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rest;
using GeoAssets.Workflow.Targets;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Web.Tests.Services;

/// <summary>
/// XD01-568 — <see cref="OrderTypeCatalogLoader"/> over the real <see cref="RestOrderTypeRepository"/>: a failed load of the
/// server's order types (a vertical's 401 or 5xx through the gateway, a refused connection, an invalid answer) never stops
/// the client's startup — it keeps the built-in defaults, reports <see cref="OrderTypeCatalogStatus.Unavailable"/>, retries
/// in the background with a <see cref="TimeProvider"/> backoff and loads on demand once the service is back; a missing token
/// is still the sign-in's business (XD01-516); cancellation is honoured.
/// </summary>
public sealed class OrderTypeCatalogLoaderResilienceTests : IDisposable
{
    private const string PoleWork = "shared-use-pole-work";

    private readonly FakeTimeProvider _clock = new();
    private readonly AnsweringHandler _handler = new();
    private readonly HttpClient _http;
    private readonly OrderTypeRegistry _registry = new ServiceCollection().AddOrderTypeRegistry()
        .BuildServiceProvider().GetRequiredService<OrderTypeRegistry>();
    private readonly List<OrderTypeCatalogStatus> _changes = [];

    public OrderTypeCatalogLoaderResilienceTests()
    {
        _http = new HttpClient(_handler) { BaseAddress = new Uri("https://gateway.test/api/v/neutral-operator/workflow/") };
    }

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
    }

    private static OrderType PoleWorkType() => new()
    {
        Id = PoleWork,
        DisplayName = "Shared-use pole work",
        TargetPolicy = new OrderTargetPolicy { TargetAssetTypeIds = ["pole"] },
    };

    private static HttpResponseMessage Ok() =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { PoleWorkType() }, options: GeoJsonSerializer.Options) };

    /// <summary>Answers each request with <see cref="Answer"/> and counts them.</summary>
    private sealed class AnsweringHandler : HttpMessageHandler
    {
        private int _calls;

        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Answer { get; set; } =
            (_, _) => Task.FromResult(Ok());

        public int Calls => Volatile.Read(ref _calls);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Answer(request, cancellationToken);
        }
    }

    private void AnswerWith(HttpStatusCode status) => _handler.Answer = (_, _) => Task.FromResult(new HttpResponseMessage(status));

    private void AnswerOk() => _handler.Answer = (_, _) => Task.FromResult(Ok());

    private OrderTypeCatalogLoader Sut(IOrderTypeRepository? repository = null)
    {
        var sut = new OrderTypeCatalogLoader(
            _registry, repository ?? new RestOrderTypeRepository(_http), _clock, NullLogger<OrderTypeCatalogLoader>.Instance);
        sut.StatusChanged += () =>
        {
            lock (_changes) _changes.Add(sut.Status);
        };
        return sut;
    }

    private void ShouldOfferOnlyTheDefaults()
    {
        _registry.Find(PoleWork).Should().BeNull();
        _registry.All.Select(t => t.Id).Should().Contain(["inspection", "maintenance", "emergency-repair"]);
    }

    // ─── Startup ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Startup_TheServerAnswersAFailure_BootsWithTheDefaults_AndReportsUnavailable(HttpStatusCode status)
    {
        AnswerWith(status);
        using var sut = Sut();

        var act = sut.LoadAtStartupAsync;

        await act.Should().NotThrowAsync();
        sut.Status.Should().Be(OrderTypeCatalogStatus.Unavailable);
        sut.IsLoaded.Should().BeFalse();
        _changes.Should().Equal(OrderTypeCatalogStatus.Unavailable);
        ShouldOfferOnlyTheDefaults();
    }

    [Fact]
    public async Task Startup_TheBrowserCannotReachTheGateway_BootsWithTheDefaults()
    {
        _handler.Answer = (_, _) => throw new HttpRequestException(
            HttpRequestError.ConnectionError, "TypeError: Failed to fetch", new SocketException((int)SocketError.ConnectionRefused));
        using var sut = Sut();

        await sut.LoadAtStartupAsync();

        sut.Status.Should().Be(OrderTypeCatalogStatus.Unavailable);
        ShouldOfferOnlyTheDefaults();
    }

    [Fact]
    public async Task Startup_ARealConnectionIsRefused_BootsWithTheDefaults()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/api/v/neutral-operator/workflow/") };
        using var sut = Sut(new RestOrderTypeRepository(http));

        await sut.LoadAtStartupAsync();

        sut.Status.Should().Be(OrderTypeCatalogStatus.Unavailable);
        ShouldOfferOnlyTheDefaults();
    }

    [Fact]
    public async Task Startup_AnInvalidAnswer_BootsWithTheDefaults()
    {
        _handler.Answer = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>proxy error</html>", System.Text.Encoding.UTF8, "application/json"),
        });
        using var sut = Sut();

        await sut.LoadAtStartupAsync();

        sut.Status.Should().Be(OrderTypeCatalogStatus.Unavailable);
        ShouldOfferOnlyTheDefaults();
    }

    [Fact]
    public async Task Startup_ATypeWithAnInvalidTargetPolicy_BootsWithTheDefaults_AndRegistersNone()
    {
        var invalid = new OrderType { Id = "broken", DisplayName = "Broken", TargetPolicy = new OrderTargetPolicy() };
        _handler.Answer = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new[] { PoleWorkType(), invalid }, options: GeoJsonSerializer.Options),
        });
        using var sut = Sut();

        await sut.LoadAtStartupAsync();

        sut.Status.Should().Be(OrderTypeCatalogStatus.Unavailable);
        _registry.Find("broken").Should().BeNull();
        ShouldOfferOnlyTheDefaults();
    }

    [Fact]
    public async Task Startup_WithoutAToken_StaysPending_AndLeavesTheRetryToTheSignIn()
    {
        var repository = new TokenlessRepository();
        using var sut = Sut(repository);

        await sut.LoadAtStartupAsync();
        _clock.Advance(OrderTypeCatalogLoader.MaxRetryDelay * 2);

        sut.Status.Should().Be(OrderTypeCatalogStatus.Pending);
        repository.Calls.Should().Be(1, "a missing token is retried on sign-in (XD01-516), not on a timer");
        _changes.Should().BeEmpty();
    }

    [Fact]
    public async Task Startup_ASlowLoad_StartsAfterTheBudget_AndFinishesInTheBackground()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Answer = async (_, ct) =>
        {
            await release.Task.WaitAsync(ct);
            return Ok();
        };
        using var sut = Sut();

        var startup = sut.LoadAtStartupAsync();
        await WaitForAsync(() => _handler.Calls == 1);
        startup.IsCompleted.Should().BeFalse();
        _clock.Advance(OrderTypeCatalogLoader.StartupBudget);
        await startup;

        sut.Status.Should().Be(OrderTypeCatalogStatus.Pending);
        ShouldOfferOnlyTheDefaults();

        release.SetResult();
        await WaitForAsync(() => sut.IsLoaded);
        _registry.Find(PoleWork).Should().NotBeNull();
    }

    [Fact]
    public async Task Startup_TheServerAnswers_LoadsItsTypes()
    {
        using var sut = Sut();

        await sut.LoadAtStartupAsync();

        sut.Status.Should().Be(OrderTypeCatalogStatus.Loaded);
        _changes.Should().Equal(OrderTypeCatalogStatus.Loaded);
        _registry.Find(PoleWork)!.TargetPolicy.Should().NotBeNull();
    }

    // ─── Background retries ─────────────────────────────────────────────────

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(6, 160)]
    [InlineData(7, 300)]
    [InlineData(1_000, 300)]
    public void RetryDelay_DoublesFromFiveSeconds_UpToFiveMinutes(int failures, int seconds) =>
        OrderTypeCatalogLoader.RetryDelay(failures).Should().Be(TimeSpan.FromSeconds(seconds));

    [Fact]
    public async Task AfterAFailure_RetriesOnTheClock_WithBackoff_UntilTheServiceIsBack()
    {
        AnswerWith(HttpStatusCode.ServiceUnavailable);
        using var sut = Sut();
        await sut.LoadAtStartupAsync();
        _handler.Calls.Should().Be(1);

        _clock.Advance(OrderTypeCatalogLoader.FirstRetryDelay - TimeSpan.FromMilliseconds(1));
        _handler.Calls.Should().Be(1, "not before the first delay");
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        await WaitForAsync(() => sut.ConsecutiveFailures == 2);   // the retry failed and scheduled the next one
        _handler.Calls.Should().Be(2);
        sut.Status.Should().Be(OrderTypeCatalogStatus.Unavailable);

        _clock.Advance(OrderTypeCatalogLoader.RetryDelay(2) - TimeSpan.FromMilliseconds(1));
        _handler.Calls.Should().Be(2, "the second delay is twice the first");

        AnswerOk();
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        await WaitForAsync(() => sut.IsLoaded);

        _registry.Find(PoleWork).Should().NotBeNull();
        _changes.Should().Equal(OrderTypeCatalogStatus.Unavailable, OrderTypeCatalogStatus.Loaded);

        _clock.Advance(TimeSpan.FromHours(1));
        _handler.Calls.Should().Be(3, "no retry once loaded");
    }

    [Fact]
    public async Task Dispose_StopsTheRetries()
    {
        AnswerWith(HttpStatusCode.ServiceUnavailable);
        var sut = Sut();
        await sut.LoadAtStartupAsync();

        sut.Dispose();
        _clock.Advance(TimeSpan.FromHours(1));

        _handler.Calls.Should().Be(1);
    }

    // ─── On demand (the service-order UI opens) ─────────────────────────────

    [Fact]
    public async Task OnDemand_AfterAFailure_LoadsAtOnce_OnceTheServiceIsBack_AndStopsTheRetries()
    {
        AnswerWith(HttpStatusCode.ServiceUnavailable);
        using var sut = Sut();
        await sut.LoadAtStartupAsync();

        AnswerOk();
        await sut.EnsureLoadedAsync(CancellationToken.None);

        sut.Status.Should().Be(OrderTypeCatalogStatus.Loaded);
        _registry.Find(PoleWork).Should().NotBeNull();
        _clock.Advance(TimeSpan.FromHours(1));
        _handler.Calls.Should().Be(2);
    }

    [Fact]
    public async Task OnDemand_StillFailing_StaysUnavailable_WithoutThrowing()
    {
        AnswerWith(HttpStatusCode.Unauthorized);
        using var sut = Sut();
        await sut.LoadAtStartupAsync();

        var act = () => sut.EnsureLoadedAsync(CancellationToken.None);

        await act.Should().NotThrowAsync();
        sut.Status.Should().Be(OrderTypeCatalogStatus.Unavailable);
        _handler.Calls.Should().Be(2);
        _changes.Should().Equal(OrderTypeCatalogStatus.Unavailable);
    }

    [Fact]
    public async Task OnDemand_AlreadyLoaded_DoesNotCallTheServer()
    {
        using var sut = Sut();
        await sut.LoadAtStartupAsync();

        await sut.EnsureLoadedAsync(CancellationToken.None);

        _handler.Calls.Should().Be(1);
    }

    [Fact]
    public async Task OnDemand_Cancelled_Throws_AndLeavesTheStatus()
    {
        AnswerWith(HttpStatusCode.ServiceUnavailable);
        using var sut = Sut();
        await sut.LoadAtStartupAsync();
        _handler.Answer = async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, _clock, ct);
            return Ok();
        };
        using var cts = new CancellationTokenSource();

        var load = sut.EnsureLoadedAsync(cts.Token);
        await WaitForAsync(() => _handler.Calls == 2);
        await cts.CancelAsync();

        await load.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>();
        sut.Status.Should().Be(OrderTypeCatalogStatus.Unavailable);
    }

    /// <summary>Waits (real time, at most 10 s) for a background continuation to make <paramref name="condition"/> hold.</summary>
    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (timeout.IsCancellationRequested) throw new Xunit.Sdk.XunitException("The condition never held.");
            await Task.Delay(TimeSpan.FromMilliseconds(5), TimeProvider.System, CancellationToken.None);
        }
    }

    /// <summary>Fails as the token-carrying client does before the sign-in callback completed.</summary>
    private sealed class TokenlessRepository : IOrderTypeRepository
    {
        private sealed class FakeNavigation : NavigationManager
        {
            public FakeNavigation() => Initialize("https://app.test/", "https://app.test/authentication/login-callback");

            protected override void NavigateToCore(string uri, NavigationOptions options)
            {
            }
        }

        public int Calls { get; private set; }

        public Task<IReadOnlyList<OrderType>> GetAllAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromException<IReadOnlyList<OrderType>>(new AccessTokenNotAvailableException(
                new FakeNavigation(),
                new AccessTokenResult(AccessTokenResultStatus.RequiresRedirect, null!, "authentication/login", null),
                ["api://kernel/access_as_user"]));
        }

        public Task<OrderType?> GetByIdAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(OrderType orderType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(OrderType orderType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
