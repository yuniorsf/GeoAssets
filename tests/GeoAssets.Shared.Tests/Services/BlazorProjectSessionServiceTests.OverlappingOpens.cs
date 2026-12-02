using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-515 — overlapping opens: <c>MainLayout</c>'s fire-and-forget default open still reconnecting when the boot
/// dialog opens another Project. The later call wins; the superseded one's late reconnects never reach the pool, so the
/// open Project's providers, dirty flag and save hold only its own entries.
/// </summary>
public partial class BlazorProjectSessionServiceTests
{
    /// <summary>A plugin whose reconnects wait for <paramref name="gate"/> — a silo answering slowly.</summary>
    private sealed class GatedProviderPlugin(string id, TaskCompletionSource gate) : IProviderPlugin
    {
        public string Id => id;
        public string DisplayName => id;
        public string Description => "";
        public IReadOnlyList<ProviderConfigField> ConfigFields => [];

        public async Task<IAssetProvider> CreateAsync(ProviderConfig config, IServiceProvider services, CancellationToken ct = default)
        {
            await gate.Task.WaitAsync(ct);
            return new FakeAssetProvider();
        }
    }

    private static ProjectProviderEntry Entry(int position, string name, string pluginId) =>
        new() { Position = position, Name = name, PluginId = pluginId, IsOpen = true, IsEnabled = true };

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The Default Project (General: States, then two slow silos) and its fork with its own two entries.</summary>
    private static (Project General, Project Fork) DefaultAndFork(string generalSiloPlugin, string forkPlugin)
    {
        var general = GeneralProject();
        general.ViewState = new ProjectViewState { Lat = 1, Lon = 1, Zoom = 3 };
        general.Providers = [Entry(0, "States", "fast"), Entry(1, "COELBA", generalSiloPlugin), Entry(2, "CEMAR", generalSiloPlugin)];

        var fork = UserProjectAllScopesNull(general.Id);
        fork.Name = "Distribuidoras";
        fork.Providers = [Entry(0, "CEMAR", forkPlugin), Entry(1, "COELBA", forkPlugin)];
        fork.ViewState = new ProjectViewState { Lat = -2.5, Lon = -44.2, Zoom = 14 };
        return (general, fork);
    }

    [Fact]
    public async Task OverlappingOpens_TheEarlierOpensLateReconnects_NeverReachTheLaterProject()
    {
        var gate = Gate();
        var (general, fork) = DefaultAndFork(generalSiloPlugin: "slow", forkPlugin: "fast");
        var client = new FakeProjectClient(general, fork);
        var pool = new ProviderPool();
        using var sut = BuildSut(client, pool, out var mapInterop, new FakeProviderPlugin("fast"), new GatedProviderPlugin("slow", gate));
        var currentChanges = new List<string?>();
        sut.CurrentChanged += (_, _) => currentChanges.Add(sut.Current?.Name);

        var openDefault = sut.OpenAsync(general.Id);    // MainLayout's auto-open, held on its silos
        await sut.OpenAsync(fork.Id);                   // the boot dialog's Project tab
        gate.SetResult();                               // the Default's silos answer late
        await openDefault;

        pool.All.Select(e => e.Name).Should().Equal("CEMAR", "COELBA");
        sut.Current!.Id.Should().Be(fork.Id);
        sut.IsDirty.Should().BeFalse();
        currentChanges.Should().Equal("Distribuidoras");
        mapInterop.SetViewCalls.Should().ContainSingle().Which.Zoom.Should().Be(14, "the superseded open never moves the map");

        await sut.SaveAsync();
        client.Calls.Should().NotContain(c => c.Scope == "providers", "nothing changed the fork's providers");
        (await client.GetByIdAsync(fork.Id))!.Providers!.Select(p => p.Name).Should().Equal("CEMAR", "COELBA");
    }

    [Fact]
    public async Task OverlappingOpens_BothSlow_TheEarlierFinishingFirst_StillLeavesOnlyTheLaterProject()
    {
        var generalGate = Gate();
        var forkGate = Gate();
        var (general, fork) = DefaultAndFork(generalSiloPlugin: "slow-general", forkPlugin: "slow-fork");
        var client = new FakeProjectClient(general, fork);
        var pool = new ProviderPool();
        using var sut = BuildSut(client, pool, out _,
            new FakeProviderPlugin("fast"), new GatedProviderPlugin("slow-general", generalGate), new GatedProviderPlugin("slow-fork", forkGate));

        var openDefault = sut.OpenAsync(general.Id);
        var openFork = sut.OpenAsync(fork.Id);
        generalGate.SetResult();
        await openDefault;
        pool.All.Should().BeEmpty("the superseded open restores nothing, even while the later one is still reconnecting");

        forkGate.SetResult();
        await openFork;

        pool.All.Select(e => e.Name).Should().Equal("CEMAR", "COELBA");
        sut.Current!.Id.Should().Be(fork.Id);
        sut.LastReconnectFailures.Should().BeEmpty();
    }

    [Fact]
    public async Task OverlappingOpens_PoolChangesAfterwards_TrackTheLaterProjectOnly()
    {
        var gate = Gate();
        var (general, fork) = DefaultAndFork(generalSiloPlugin: "slow", forkPlugin: "fast");
        var client = new FakeProjectClient(general, fork);
        var pool = new ProviderPool();
        using var sut = BuildSut(client, pool, out _, new FakeProviderPlugin("fast"), new GatedProviderPlugin("slow", gate));

        var openDefault = sut.OpenAsync(general.Id);
        await sut.OpenAsync(fork.Id);
        gate.SetResult();
        await openDefault;

        pool.Add("Shapefile", new FakeAssetProvider(), "fast");

        sut.IsDirty.Should().BeTrue();
        sut.Current!.Providers!.Select(p => p.Name).Should().Equal("CEMAR", "COELBA", "Shapefile");
        await sut.SaveAsync();
        (await client.GetByIdAsync(fork.Id))!.Providers!.Select(p => p.Name).Should().Equal("CEMAR", "COELBA", "Shapefile");
        client.Calls.Should().ContainSingle(c => c.Scope == "providers").Which.RequestedId.Should().Be(fork.Id);
    }

    [Fact]
    public async Task CloseDuringAnOpenInFlight_LeavesNothingOfThatOpenBehind()
    {
        var gate = Gate();
        var (general, _) = DefaultAndFork(generalSiloPlugin: "slow", forkPlugin: "fast");
        var client = new FakeProjectClient(general);
        var pool = new ProviderPool();
        using var sut = BuildSut(client, pool, out var mapInterop, new FakeProviderPlugin("fast"), new GatedProviderPlugin("slow", gate));

        var openDefault = sut.OpenAsync(general.Id);
        await sut.CloseAsync();
        gate.SetResult();
        await openDefault;

        pool.All.Should().BeEmpty();
        sut.Current.Should().BeNull();
        sut.IsDirty.Should().BeFalse();
        mapInterop.SetViewCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task DiscardDuringAnOpenInFlight_RestoresTheOpenedProjectOnce()
    {
        var gate = Gate();
        var (general, _) = DefaultAndFork(generalSiloPlugin: "slow", forkPlugin: "fast");
        var client = new FakeProjectClient(general);
        var pool = new ProviderPool();
        using var sut = BuildSut(client, pool, out _, new FakeProviderPlugin("fast"), new GatedProviderPlugin("slow", gate));

        var open = sut.OpenAsync(general.Id);
        var discard = sut.DiscardChangesAsync();
        gate.SetResult();
        await open;
        await discard;

        pool.All.Select(e => e.Name).Should().Equal("States", "COELBA", "CEMAR");
        sut.IsDirty.Should().BeFalse();
    }
}
