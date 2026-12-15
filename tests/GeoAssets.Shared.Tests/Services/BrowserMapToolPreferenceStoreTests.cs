using Bunit;
using FluentAssertions;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-687 — <see cref="BrowserMapToolPreferenceStore"/>, where the Web keeps the map tool bar's remembered choices: the
/// browser's <c>localStorage</c> under the bar's key; storage the page can't use (a script failure, a lost circuit) reads
/// as nothing and drops the write; and <see cref="PanelStateServiceExtensions.AddGeoAssetsPanelState"/> registers it only
/// when the host has no store of its own (MAUI's preferences).
/// </summary>
public sealed class BrowserMapToolPreferenceStoreTests : BunitContext
{
    private const string Key = "geoassets.mapTools.user-1.kernel";
    private const string Value = """{"lastSelectTool":"Box"}""";

    private BrowserMapToolPreferenceStore Store => new(JSInterop.JSRuntime);

    [Fact]
    public async Task GetAsync_ReadsTheKeyFromLocalStorage()
    {
        JSInterop.Setup<string?>("localStorage.getItem", Key).SetResult(Value);

        (await Store.GetAsync(Key)).Should().Be(Value);
    }

    [Fact]
    public async Task GetAsync_OfAKeyNeverStored_IsNull()
    {
        JSInterop.Setup<string?>("localStorage.getItem", Key).SetResult(null);

        (await Store.GetAsync(Key)).Should().BeNull();
    }

    [Fact]
    public async Task GetAsync_PassesTheCallersToken()
    {
        JSInterop.Setup<string?>("localStorage.getItem", Key).SetResult(Value);
        using var cts = new CancellationTokenSource();

        await Store.GetAsync(Key, cts.Token);

        JSInterop.Invocations["localStorage.getItem"].Should().ContainSingle()
            .Which.CancellationToken.Should().Be(cts.Token);
    }

    [Fact]
    public async Task SetAsync_WritesTheKeyAndValueToLocalStorage()
    {
        JSInterop.SetupVoid("localStorage.setItem", Key, Value).SetVoidResult();

        await Store.SetAsync(Key, Value);

        JSInterop.Invocations["localStorage.setItem"].Should().ContainSingle()
            .Which.Arguments.Should().Equal(Key, Value);
    }

    public static TheoryData<Exception> StorageFailures => new()
    {
        new JSException("localStorage is not available"),
        new JSDisconnectedException("the circuit is gone"),
    };

    [Theory]
    [MemberData(nameof(StorageFailures))]
    public async Task GetAsync_WhenStorageFails_IsNull(Exception failure)
    {
        JSInterop.Setup<string?>("localStorage.getItem", Key).SetException(failure);

        (await Store.GetAsync(Key)).Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(StorageFailures))]
    public Task SetAsync_WhenStorageFails_DropsTheWriteQuietly(Exception failure)
    {
        JSInterop.SetupVoid("localStorage.setItem", Key, Value).SetException(failure);

        var write = () => Store.SetAsync(Key, Value);

        return write.Should().NotThrowAsync();
    }

    // ── Registration ─────────────────────────────────────────────────────────

    private sealed class HostStore : IMapToolPreferenceStore
    {
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public void AddGeoAssetsPanelState_RegistersTheBrowserStoreAsScoped()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IJSRuntime>(new BunitJSInterop().JSRuntime);
        services.AddGeoAssetsPanelState();

        var descriptor = services.Should().ContainSingle(d => d.ServiceType == typeof(IMapToolPreferenceStore)).Subject;
        descriptor.Lifetime.Should().Be(ServiceLifetime.Scoped);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IMapToolPreferenceStore>().Should().BeOfType<BrowserMapToolPreferenceStore>();
    }

    [Fact]
    public void AddGeoAssetsPanelState_KeepsAHostsOwnStore_RegisteredBefore()
    {
        var services = new ServiceCollection();
        var hostStore = new HostStore();
        services.AddSingleton<IMapToolPreferenceStore>(hostStore);
        services.AddGeoAssetsPanelState();

        services.Should().ContainSingle(d => d.ServiceType == typeof(IMapToolPreferenceStore),
            "the MAUI app registers its preferences store first");
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IMapToolPreferenceStore>().Should().BeSameAs(hostStore);
    }
}
