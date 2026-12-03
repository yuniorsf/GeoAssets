using GeoAssets.Core.Messaging;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Infrastructure.Observability;
using GeoAssets.Workflow.Messaging.Protobuf;
using GeoAssets.Workflow.Messaging.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GeoAssets.Workflow.Messaging.Kafka.Tests.Live;

/// <summary>
/// One process consuming a topic (XD01-527): a host running <see cref="KafkaIntegrationEventConsumer{TEvent}"/> as it is
/// registered in production (<see cref="WorkflowKafkaServiceExtensions.AddKafkaIntegrationConsumer{TEvent, THandler}(IServiceCollection, Action{KafkaConsumerOptions})"/>),
/// its handler writing to <see cref="Log"/> and its inbox in memory (<see cref="Inbox"/>).
/// </summary>
internal sealed class KafkaConsumerHost : IAsyncDisposable
{
    public const string ConsumerName = "tests.kafka-live";

    private readonly IHost _host;

    private KafkaConsumerHost(IHost host, DeliveryLog<AssetMutationBatchRequestedEvent> log, ConcurrentInbox inbox)
    {
        _host = host;
        Log = log;
        Inbox = inbox;
    }

    public DeliveryLog<AssetMutationBatchRequestedEvent> Log { get; }

    public ConcurrentInbox Inbox { get; }

    public static async Task<KafkaConsumerHost> StartAsync(string topic, string groupId, Action<KafkaConsumerOptions>? configure = null)
    {
        var bootstrap = await KafkaBroker.BootstrapServersAsync();
        var log = new DeliveryLog<AssetMutationBatchRequestedEvent>();
        var inbox = new ConcurrentInbox();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        builder.Services.AddSingleton(new GeoAssetsActivitySource("1.0.0"));
        builder.Services.AddSingleton<IIntegrationMessageSerializer, ProtobufIntegrationMessageSerializer>();
        builder.Services.AddSingleton<IIdempotentInbox>(inbox);
        builder.Services.AddSingleton(log);
        builder.Services.AddKafkaIntegrationConsumer<AssetMutationBatchRequestedEvent, LoggingHandler<AssetMutationBatchRequestedEvent>>(options =>
        {
            options.BootstrapServers = bootstrap;
            options.TopicName = topic;
            options.GroupId = groupId;
            options.ConsumerName = ConsumerName;
            configure?.Invoke(options);
        });

        var host = builder.Build();
        await host.StartAsync();
        return new KafkaConsumerHost(host, log, inbox);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();
    }
}
