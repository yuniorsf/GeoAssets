using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using Testcontainers.ServiceBus;

namespace GeoAssets.Workflow.Messaging.ServiceBus.Tests.Live;

/// <summary>
/// The test assembly's one Azure Service Bus Emulator (XD01-527): Microsoft's emulator container — with the SQL Server
/// container it stores its entities in, which Testcontainers starts and wires on a network of their own — started on first
/// use and shared by every live class of the assembly. The emulator cannot create entities from a client's request, so they
/// are declared in <c>Live/Config.json</c> (topics, subscriptions, filter rules), one topic per test: tests never share a
/// topic. A static rather than xUnit's <c>ICollectionFixture</c>, which needs a public fixture type (CA1515). Never reused:
/// Ryuk removes both containers and the network with the test session.
/// <para>
/// The emulator image is published for <c>linux/arm64</c>; its SQL Server
/// (<c>mcr.microsoft.com/mssql/server:2022-CU14-ubuntu-22.04</c>) only for <c>linux/amd64</c>, so on Apple Silicon it runs
/// emulated — slower to start, and about 2 GB of the Docker VM's memory.
/// </para>
/// </summary>
internal static class ServiceBusEmulator
{
    public const string Image = "mcr.microsoft.com/azure-messaging/servicebus-emulator:latest";

    private static readonly Lazy<Task<ServiceBusContainer>> Container = new(StartAsync);

    /// <summary>How long the emulator (and its SQL Server) took to start and report ready in this process.</summary>
    public static TimeSpan StartupTime { get; private set; }

    /// <summary>The emulator's connection string, starting it on first use.</summary>
    public static async Task<string> ConnectionStringAsync() => (await Container.Value).GetConnectionString();

    /// <summary>A client of the emulator; dispose it.</summary>
    public static async Task<ServiceBusClient> ClientAsync() => new(await ConnectionStringAsync());

    private static async Task<ServiceBusContainer> StartAsync()
    {
        var container = new ServiceBusBuilder(Image)
            .WithAcceptLicenseAgreement(true)
            .WithConfig(Path.Combine(AppContext.BaseDirectory, "Live", "Config.json"))
            .Build();
        var started = Stopwatch.StartNew();
        await container.StartAsync();
        StartupTime = started.Elapsed;
        return container;
    }
}
