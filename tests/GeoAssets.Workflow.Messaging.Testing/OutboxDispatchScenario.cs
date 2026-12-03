using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Services;
using GeoAssets.Infrastructure.Observability;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>
/// The transactional outbox over a live broker (XD01-527): a row staged in a host's <see cref="ServiceOrderDbContext"/> is
/// claimed by the host's outbox relay (<see cref="WorkflowMessagingHostExtensions.AddServerWorkflowMessaging"/> with a
/// broker), published to the broker, consumed by a broker consumer registered through the chassis
/// (<see cref="IntegrationConsumerHostExtensions.AddWorkflowIntegrationConsumer{TEvent, THandler}"/>), recorded in the
/// consumer's EF inbox, and the row is marked dispatched. Each suite runs it over its own broker.
/// </summary>
public static class OutboxDispatchScenario
{
    /// <summary>The configuration key of the probe consumer (<c>…Consumer:Consumers:{key}</c>).</summary>
    public const string ConsumerKey = "OutboxProbe";

    /// <summary>The inbox consumer name the probe's deliveries are deduplicated under.</summary>
    public const string ConsumerName = "tests.outbox-probe";

    private const string Requested = IntegrationEventTypes.AssetMutationBatchRequestedV1;

    /// <summary>Stages one batch request on the outbox of a host configured by <paramref name="settings"/> and follows it to the consumer.</summary>
    public static async Task StagedRowReachesTheConsumerAsync(IReadOnlyDictionary<string, string?> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await using var database = await SagaDatabases.CreateKernelAsync();
        var log = new DeliveryLog<AssetMutationBatchRequestedEvent>();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings);
        var services = builder.Services;
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new GeoAssetsActivitySource("1.0.0"));
        services.AddSingleton(new GeoAssetsMeter("1.0.0"));
        services.AddScoped<ITenantOrganizationScope, TenantOrganizationScope>();
        services.AddScoped<ITenantContext, OrganizationScopeTenantContext>();
        services.AddOrderTypeRegistry();
        services.AddWorkflowPersistence(o => o.UseNpgsql(database.ConnectionString, npgsql => npgsql.MigrationsAssembly(SagaDatabases.KernelMigrationsAssembly)));
        services.AddServerWorkflowMessaging(builder.Configuration);
        services.AddSingleton(log);
        services.AddWorkflowIntegrationConsumer<AssetMutationBatchRequestedEvent, LoggingHandler<AssetMutationBatchRequestedEvent>>(
            builder.Configuration, new IntegrationConsumerRegistration(ConsumerKey, ConsumerName, Requested));

        var host = builder.Build();
        await host.StartAsync();
        try
        {
            var batchId = Guid.NewGuid();
            var correlationId = $"corr-{batchId:N}";
            Guid messageId;
            await using (var scope = host.Services.CreateAsyncScope())
            {
                messageId = await scope.ServiceProvider.GetRequiredService<IOutboxWriter>().EnqueueAsync(
                    AssetMutationBatchRequestedEvent.Create(
                        SagaScenario.CatalogInstanceId, SagaScenario.Owner, "tests", "approver-1", [], TimeProvider.System, batchId: batchId),
                    Requested,
                    partitionKey: "order-1",
                    catalogInstanceId: SagaScenario.CatalogInstanceId,
                    correlationId: correlationId);
                await scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>().SaveChangesAsync();
            }

            await Eventually.UntilAsync(() => log.Handled.Count > 0, "the staged row reaches the broker consumer");
            var delivery = log.Handled.Should().ContainSingle().Subject;
            delivery.Message.BatchId.Should().Be(batchId);
            delivery.Context.MessageId.Should().Be(messageId, "the outbox row's id is the message id end to end");
            delivery.Context.MessageType.Should().Be(Requested);
            delivery.Context.CatalogInstanceId.Should().Be(SagaScenario.CatalogInstanceId);
            delivery.Context.CorrelationId.Should().Be(correlationId);
            delivery.Context.ConsumerName.Should().Be(ConsumerName);

            await Eventually.UntilAsync(
                async () => (await SagaDatabaseProbe.OutboxStatusesAsync(database.ConnectionString, Requested)).SequenceEqual([OutboxMessageStatus.Dispatched]),
                "the relay marks the row dispatched");
            await Eventually.UntilAsync(
                async () => await SagaDatabaseProbe.InboxRecordsAsync(database.ConnectionString, ConsumerName) == 1,
                "the consumer records the message in its inbox");
        }
        finally
        {
            await host.StopAsync();
            // The broker consumers are IAsyncDisposable only: the provider must be disposed asynchronously.
            await ((IAsyncDisposable)host).DisposeAsync();
        }
    }
}
