using GeoAssets.Core.Messaging;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Infrastructure.Observability;
using GeoAssets.Workflow.Messaging.Protobuf;
using GeoAssets.Workflow.Messaging.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GeoAssets.Workflow.Messaging.ServiceBus.Tests.Live;

/// <summary>
/// One process consuming a subscription (XD01-527): a host running <see cref="ServiceBusIntegrationEventConsumer{TEvent}"/>
/// as it is registered in production
/// (<see cref="WorkflowServiceBusServiceExtensions.AddServiceBusIntegrationConsumer{TEvent, THandler}(IServiceCollection, Action{ServiceBusConsumerOptions})"/>),
/// its handler writing to <see cref="Log"/> and its inbox in memory (<see cref="Inbox"/>).
/// </summary>
internal sealed class ServiceBusConsumerHost : IAsyncDisposable
{
    public const string ConsumerName = "tests.servicebus-live";

    private readonly IHost _host;

    private ServiceBusConsumerHost(IHost host, DeliveryLog<AssetMutationBatchRequestedEvent> log, ConcurrentInbox inbox)
    {
        _host = host;
        Log = log;
        Inbox = inbox;
    }

    public DeliveryLog<AssetMutationBatchRequestedEvent> Log { get; }

    public ConcurrentInbox Inbox { get; }

    /// <summary>Starts a consumer of <paramref name="topic"/>/<paramref name="subscription"/>, one message at a time unless <paramref name="configure"/> says otherwise.</summary>
    public static async Task<ServiceBusConsumerHost> StartAsync(
        string topic, string subscription, Action<ServiceBusConsumerOptions>? configure = null, DeliveryLog<AssetMutationBatchRequestedEvent>? log = null)
    {
        var connectionString = await ServiceBusEmulator.ConnectionStringAsync();
        log ??= new DeliveryLog<AssetMutationBatchRequestedEvent>();
        var inbox = new ConcurrentInbox();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        builder.Services.AddSingleton(new GeoAssetsActivitySource("1.0.0"));
        builder.Services.AddSingleton<IIntegrationMessageSerializer, ProtobufIntegrationMessageSerializer>();
        builder.Services.AddSingleton<IIdempotentInbox>(inbox);
        builder.Services.AddSingleton(log);
        builder.Services.AddServiceBusIntegrationConsumer<AssetMutationBatchRequestedEvent, LoggingHandler<AssetMutationBatchRequestedEvent>>(options =>
        {
            options.ConnectionString = connectionString;
            options.TopicName = topic;
            options.SubscriptionName = subscription;
            options.ConsumerName = ConsumerName;
            options.MaxConcurrentCalls = 1;
            configure?.Invoke(options);
        });

        var host = builder.Build();
        await host.StartAsync();
        return new ServiceBusConsumerHost(host, log, inbox);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync();
        // The consumer is IAsyncDisposable only: the provider must be disposed asynchronously.
        await ((IAsyncDisposable)_host).DisposeAsync();
    }
}
