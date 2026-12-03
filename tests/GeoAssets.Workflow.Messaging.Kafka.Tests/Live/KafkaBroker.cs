using System.Diagnostics;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Testcontainers.Kafka;

namespace GeoAssets.Workflow.Messaging.Kafka.Tests.Live;

/// <summary>
/// The test assembly's one Kafka broker (XD01-527): an Apache Kafka KRaft container started on first use and shared by every
/// live class of the assembly — each test takes topics of its own (<see cref="CreateTopicAsync"/>, deleted with
/// <see cref="DeleteTopicsAsync"/>), so classes stay isolated and parallel. A static rather than xUnit's
/// <c>ICollectionFixture</c>, which needs a public fixture type (CA1515). Never reused across runs: Ryuk removes it with the
/// test session.
/// <para>
/// <c>apache/kafka-native</c> is the Apache Kafka broker itself (the group coordinator, rebalance protocol and offset store
/// production's consumers talk to) compiled with GraalVM: published for <c>linux/arm64</c> as well as <c>amd64</c>, so it
/// runs natively on Apple Silicon, starts in about a second and needs no JVM heap — the lightness that made Redpanda
/// attractive, without swapping in a re-implementation of the protocol.
/// </para>
/// </summary>
internal static class KafkaBroker
{
    public const string Image = "apache/kafka-native:3.9.1";

    private static readonly Lazy<Task<KafkaContainer>> Container = new(StartAsync);

    /// <summary>How long the container took to start (and report ready) in this process.</summary>
    public static TimeSpan StartupTime { get; private set; }

    /// <summary>The broker's bootstrap address, starting the container on first use.</summary>
    public static async Task<string> BootstrapServersAsync() => (await Container.Value).GetBootstrapAddress();

    /// <summary>A new topic of its own for <paramref name="scenario"/>, with <paramref name="partitions"/> partitions.</summary>
    public static async Task<string> CreateTopicAsync(string scenario, int partitions = 1)
    {
        var topic = $"it.{scenario}.{Guid.NewGuid():N}";
        using var admin = await AdminAsync();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = partitions, ReplicationFactor = 1 }]);
        return topic;
    }

    /// <summary>Deletes <paramref name="topics"/> (a test's clean-up).</summary>
    public static async Task DeleteTopicsAsync(params string[] topics)
    {
        if (topics.Length == 0) return;
        using var admin = await AdminAsync();
        await admin.DeleteTopicsAsync(topics);
    }

    /// <summary>An admin client of the broker.</summary>
    public static async Task<IAdminClient> AdminAsync() =>
        new AdminClientBuilder(new AdminClientConfig { BootstrapServers = await BootstrapServersAsync() }).Build();

    private static async Task<KafkaContainer> StartAsync()
    {
        var container = new KafkaBuilder(Image).Build();
        var started = Stopwatch.StartNew();
        await container.StartAsync();
        StartupTime = started.Elapsed;
        return container;
    }
}
