using FluentAssertions;
using GeoAssets.Workflow.Hosting;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests.Registration;

/// <summary>
/// XD01-520 (ADR-003 D2): the registration loop publishes the vertical's order types and permissions to every silo of
/// <c>ServiceOrders:SiloSources</c> as well as the kernel — a silo's ledger looks them up in its own registry —, each silo on its
/// own: one that fails is retried on the backoff, never holds back the others, and never changes the host's readiness, which
/// stays the kernel's alone.
/// </summary>
public sealed class VerticalRegistrationSiloTests
{
    private const string OrderTypes = FakeVerticalRegistrationClient.OrderTypes;
    private const string Permissions = FakeVerticalRegistrationClient.Permissions;

    private static readonly VerticalRegistrationOptions Production = new();

    [Fact]
    public async Task EveryPass_PublishesToTheKernel_ThenToEachSilo_BothKindsInOrder()
    {
        await using var loop = new RegistrationLoop(silos: ["coelba.local", "cemar.local"]);

        await loop.StartAsync();
        await RegistrationLoop.UntilAsync(() => loop.Client.Targets.Count == 6);

        loop.Client.Targets.Should().Equal(
            (OrderTypes, null), (Permissions, null),
            (OrderTypes, "coelba.local"), (Permissions, "coelba.local"),
            (OrderTypes, "cemar.local"), (Permissions, "cemar.local"));
        loop.State.Current.Status.Should().Be(VerticalRegistrationStatus.Registered);
    }

    [Fact]
    public async Task WithoutSilos_OnlyTheKernelIsPublished()
    {
        await using var loop = new RegistrationLoop();

        await loop.StartAsync();
        await RegistrationLoop.UntilAsync(() => loop.State.Current.Status == VerticalRegistrationStatus.Registered);

        (await loop.SettledCallsAsync()).Should().Be(2);
        loop.Client.Targets.Should().OnlyContain(target => target.TenantDomain == null);
    }

    [Fact]
    public async Task AFailingSilo_LeavesTheHostRegistered_TheOtherSilosPublished_AndIsRetriedOnTheBackoff_NotTheRefresh()
    {
        await using var loop = new RegistrationLoop(silos: ["coelba.local", "cemar.local"]);
        loop.Client.SiloFails = silo => string.Equals(silo, "coelba.local", StringComparison.Ordinal);

        await loop.StartAsync();
        await RegistrationLoop.UntilAsync(() => loop.Client.Targets.Any(t => string.Equals(t.TenantDomain, "cemar.local", StringComparison.Ordinal)));

        loop.State.Current.Status.Should().Be(VerticalRegistrationStatus.Registered, "readiness is the kernel's alone");
        loop.Client.Targets.Should().Contain((Permissions, "cemar.local"), "a failing silo holds back no other");
        loop.Client.Targets.Should().NotContain((Permissions, "coelba.local"), "its order types were refused, so its permissions wait");

        loop.Client.SiloFails = _ => false;
        await loop.Time.AdvanceWhenScheduledAsync(Production.MaxDelay);
        await RegistrationLoop.UntilAsync(() => loop.Client.Targets.Contains((Permissions, "coelba.local")));

        loop.Time.GetUtcNow().Should().BeBefore(
            new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero) + Production.RefreshInterval,
            "a failed silo is retried on the backoff, long before the refresh");
    }

    [Fact]
    public async Task AFailingKernel_MakesTheHostFailing_ButTheSilosAreStillPublished()
    {
        await using var loop = new RegistrationLoop(silos: ["coelba.local"]);
        loop.Client.Fails = _ => true;

        await loop.StartAsync();
        await RegistrationLoop.UntilAsync(() => loop.Client.Targets.Contains((Permissions, "coelba.local")));

        loop.State.Current.Status.Should().Be(VerticalRegistrationStatus.Failing);
        loop.Client.Targets.Should().StartWith([(OrderTypes, null), (OrderTypes, "coelba.local"), (Permissions, "coelba.local")]);
    }
}
