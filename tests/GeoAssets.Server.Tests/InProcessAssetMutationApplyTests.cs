using System.Diagnostics;
using System.Diagnostics.Metrics;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Services;
using GeoAssets.Infrastructure.Observability;
using GeoAssets.Provider.PostgreSQL;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.NeutralOperator.Modules;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Messaging.Kafka;
using GeoAssets.Workflow.Messaging.Protobuf;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence.Outbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Server.Tests;

/// <summary>
/// How this host applies the asset mutation batches its outbox stages when it has no broker
/// (XD01-337): the in-process "publisher" the relay delivers to, the span and metrics around the
/// applier, and the registrations — present without a broker, absent with one. The database side
/// (tenant, idempotency, rollback) is covered by <c>PostgresAssetMutationBatchApplierTests</c> and,
/// end to end, by <c>OccupancyApprovalAppliedToTheCatalogTests</c>.
///
/// Other test classes emit on the same process-wide source and meter in parallel, so assertions
/// look only at this test's telemetry: spans by this test's batch id, measurements by this test's
/// meter version.
/// </summary>
public sealed class InProcessAssetMutationApplyTests : IDisposable
{
    private const string ConnectionString = "Host=localhost;Database=unused;Username=unused;Password=unused";

    private static readonly Guid Organization = new("0e0e0e0e-0000-4000-8000-000000000337");

    private readonly ProtobufIntegrationMessageSerializer _serializer = new();
    private readonly string _meterVersion = $"test-{Guid.NewGuid():N}";
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 17, 10, 0, 0, TimeSpan.Zero));
    private readonly GeoAssetsActivitySource _tracer = new("1.0.0");
    private readonly GeoAssetsMeter _metrics;
    private readonly List<Activity> _activities = [];
    private readonly List<(string Instrument, double Value, Dictionary<string, object?> Tags)> _measurements = [];
    private readonly ActivityListener _activityListener;
    private readonly MeterListener _meterListener = new();

    public InProcessAssetMutationApplyTests()
    {
        _activityListener = new ActivityListener
        {
            ShouldListenTo = source => string.Equals(source.Name, GeoAssetsActivitySource.SourceName, StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                lock (_activities) _activities.Add(activity);
            },
        };
        ActivitySource.AddActivityListener(_activityListener);

        _meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (string.Equals(instrument.Meter.Name, GeoAssetsMeter.MeterName, StringComparison.Ordinal)
                && string.Equals(instrument.Meter.Version, _meterVersion, StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument.Name, value, tags));
        _meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument.Name, value, tags));
        _meterListener.Start();

        _metrics = new GeoAssetsMeter(_meterVersion);
    }

    public void Dispose()
    {
        _activityListener.Dispose();
        _meterListener.Dispose();
        _metrics.Dispose();
        _tracer.Dispose();
    }

    private void Record(string instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var tag in tags) copy[tag.Key] = tag.Value;
        lock (_measurements) _measurements.Add((instrument, value, copy));
    }

    private List<(double Value, Dictionary<string, object?> Tags)> Measured(string instrument)
    {
        lock (_measurements)
        {
            return [.. _measurements
                .Where(m => string.Equals(m.Instrument, instrument, StringComparison.Ordinal))
                .Select(m => (m.Value, m.Tags))];
        }
    }

    private Activity Span(Guid batchId)
    {
        lock (_activities)
        {
            return _activities.Single(a =>
                string.Equals(a.OperationName, "Catalog.MutationBatchApply", StringComparison.Ordinal)
                && string.Equals(a.GetTagItem("catalog.batch.id") as string, batchId.ToString("D"), StringComparison.Ordinal));
        }
    }

    private static IConfiguration Configuration(params (string Key, string? Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build();

    private static AssetMutationBatchRequestedEvent Batch(string catalogInstanceId = "default") =>
        AssetMutationBatchRequestedEvent.Create(
            catalogInstanceId: catalogInstanceId,
            organizationId: Organization,
            requestedByService: "tests",
            performedByUserId: "approver-1",
            mutations:
            [
                new AssetFeatureMutationItem(
                    "pole-1", AssetMutationKind.UpdateAttributes, string.Empty, "pole", string.Empty, string.Empty, null, [],
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["occupancyClass"] = "High" }),
            ],
            timeProvider: TimeProvider.System,
            batchId: Guid.NewGuid());

    private IntegrationEnvelope Envelope(AssetMutationBatchRequestedEvent batch, string messageType = IntegrationEventTypes.AssetMutationBatchRequestedV1) =>
        IntegrationEnvelope.Create(
            messageType: messageType,
            schemaVersion: IntegrationEventTypes.CurrentSchemaVersion,
            partitionKey: "order-1",
            contentType: _serializer.ContentType,
            payload: _serializer.Serialize(batch),
            timeProvider: TimeProvider.System,
            catalogInstanceId: batch.CatalogInstanceId);

    private static AssetBatchAppliedEvent Applied(AssetMutationBatchRequestedEvent batch) => AssetBatchAppliedEvent.Create(
        batchId: batch.BatchId,
        catalogInstanceId: batch.CatalogInstanceId,
        organizationId: batch.OrganizationId,
        requestedByService: batch.RequestedByService,
        appliedByUserId: batch.PerformedByUserId,
        appliedItems: [new AssetBatchAppliedItem("pole-1", AssetMutationKind.UpdateAttributes, "pole", [])],
        timeProvider: TimeProvider.System);

    // ── Span and metrics ──────────────────────────────────────────────────────

    [Fact]
    public async Task ApplyAsync_Applied_TagsTheSpan_AndCountsAndTimesAnOkAttempt()
    {
        var batch = Batch();
        var inner = new StubApplier { OnApply = () => _clock.Advance(TimeSpan.FromMilliseconds(40)) };
        var sut = new ObservableAssetMutationBatchApplier(inner, _tracer, _metrics, _clock);

        var applied = await sut.ApplyAsync(batch, CancellationToken.None);

        applied.BatchId.Should().Be(batch.BatchId);
        var span = Span(batch.BatchId);
        span.GetTagItem("catalog.instance.id").Should().Be("default");
        span.GetTagItem("organization.id").Should().Be(Organization.ToString("D"));
        span.GetTagItem("catalog.batch.mutations").Should().Be(1);
        span.GetTagItem("catalog.batch.applied_items").Should().Be(1);
        span.Status.Should().Be(ActivityStatusCode.Unset);
        Measured("geoassets.catalog.mutation_batches").Should().ContainSingle()
            .Which.Should().Match<(double Value, Dictionary<string, object?> Tags)>(m =>
                m.Value == 1 && Equals(m.Tags["outcome"], ObservableAssetMutationBatchApplier.OutcomeOk) && m.Tags.Count == 1);
        Measured("geoassets.catalog.mutation_batch.duration").Should().ContainSingle()
            .Which.Value.Should().Be(40);
    }

    [Theory]
    [InlineData(typeof(KeyNotFoundException), ObservableAssetMutationBatchApplier.OutcomeRejected)]
    [InlineData(typeof(ArgumentException), ObservableAssetMutationBatchApplier.OutcomeRejected)]
    [InlineData(typeof(NotSupportedException), ObservableAssetMutationBatchApplier.OutcomeRejected)]
    [InlineData(typeof(GeoFeatureAttributeValidationException), ObservableAssetMutationBatchApplier.OutcomeRejected)]
    [InlineData(typeof(GeoFeatureGeometryMismatchException), ObservableAssetMutationBatchApplier.OutcomeRejected)]
    [InlineData(typeof(GeoFeatureIdentifierException), ObservableAssetMutationBatchApplier.OutcomeRejected)]
    [InlineData(typeof(OperationCanceledException), ObservableAssetMutationBatchApplier.OutcomeCancelled)]
    [InlineData(typeof(TimeoutException), ObservableAssetMutationBatchApplier.OutcomeError)]
    [InlineData(typeof(InvalidOperationException), ObservableAssetMutationBatchApplier.OutcomeError)]
    public async Task ApplyAsync_Failed_MarksTheSpanWithTheExceptionTypeOnly_CountsTheOutcome_AndRethrows(Type exceptionType, string outcome)
    {
        ArgumentNullException.ThrowIfNull(exceptionType);
        var batch = Batch();
        var failure = (Exception)Activator.CreateInstance(exceptionType, "secret detail")!;
        var sut = new ObservableAssetMutationBatchApplier(new StubApplier { Failure = failure }, _tracer, _metrics, _clock);

        var act = () => sut.ApplyAsync(batch, CancellationToken.None);

        (await act.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(failure);
        var span = Span(batch.BatchId);
        span.Status.Should().Be(ActivityStatusCode.Error);
        span.StatusDescription.Should().Be(exceptionType.Name);
        span.GetTagItem("catalog.batch.outcome").Should().Be(outcome);
        Measured("geoassets.catalog.mutation_batches").Should().ContainSingle().Which.Tags["outcome"].Should().Be(outcome);
        Measured("geoassets.catalog.mutation_batch.duration").Should().ContainSingle().Which.Tags["outcome"].Should().Be(outcome);
    }

    [Fact]
    public Task Decorator_InvalidArguments_Throw()
    {
        var sut = new ObservableAssetMutationBatchApplier(new StubApplier(), _tracer, _metrics, _clock);

        ((Action)(() => _ = new ObservableAssetMutationBatchApplier(null!, _tracer, _metrics, _clock))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new ObservableAssetMutationBatchApplier(new StubApplier(), null!, _metrics, _clock))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new ObservableAssetMutationBatchApplier(new StubApplier(), _tracer, null!, _clock))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new ObservableAssetMutationBatchApplier(new StubApplier(), _tracer, _metrics, null!))).Should().Throw<ArgumentNullException>();
        return ((Func<Task>)(() => sut.ApplyAsync(null!, CancellationToken.None))).Should().ThrowAsync<ArgumentNullException>();
    }

    // ── Host wiring ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("None")]
    [InlineData("none")]
    public void AddServerAssetMutationApply_WithNoTransport_RunsTheRelayOnAssetBatchesOnly_ThroughTheDecoratedPostgresApplier(string? transport)
    {
        var configuration = Configuration(
            (WorkflowMessagingHostExtensions.OutboxTransportKey, transport),
            (OrderOccupancyHostExtensions.CatalogInstanceIdKey, " west "));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton(_tracer);
        services.AddSingleton(_metrics);
        services.AddServerWorkflowMessaging(configuration);

        services.AddPostgresAssetMutationBatchApplier(ConnectionString);
        services.AddServerAssetMutationApply(configuration);
        using var provider = services.BuildServiceProvider(validateScopes: true);

        provider.GetRequiredService<IAssetMutationBatchApplier>().Should().BeSameAs(provider.GetRequiredService<PostgresAssetMutationBatchApplier>());
        provider.GetRequiredService<PostgresAssetMutationBatchApplier>().Should().NotBeNull();
        provider.GetRequiredService<IIntegrationEventPublisher>().Should().BeOfType<InProcessIntegrationEventPublisher>();
        provider.GetServices<IHostedService>().Should().ContainSingle().Which.Should().BeOfType<OutboxRelayProcessor>();
        var options = provider.GetRequiredService<IOptions<OutboxRelayOptions>>().Value;
        options.WorkerId.Should().Be(IntegrationConsumerHostExtensions.InProcessRelayWorkerId);
        options.MessageTypes.Should().Equal(IntegrationEventTypes.AssetMutationBatchRequestedV1);
    }

    [Fact]
    public async Task AddServerAssetMutationApply_ThePublisherServesTheConfiguredCatalogInstance()
    {
        var configuration = Configuration((OrderOccupancyHostExtensions.CatalogInstanceIdKey, " west "));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton(_tracer);
        services.AddSingleton(_metrics);
        services.AddServerWorkflowMessaging(configuration);
        KernelApplyDoubles.Replace(services);
        services.AddPostgresAssetMutationBatchApplier(ConnectionString);
        services.AddServerAssetMutationApply(configuration);
        await using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IIntegrationEventPublisher>().PublishAsync(Envelope(Batch("default")));

        (await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*'default'*'west'*"))
            .Which.Should().NotBeOfType<NotSupportedException>("a misaddressed batch is neither applied nor answered: it is not this host's");
    }

    private ServiceProvider RelayProvider(IConfiguration configuration, CapturingLoggerProvider logs)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs));
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton(_tracer);
        services.AddSingleton(_metrics);
        services.AddServerWorkflowMessaging(configuration);
        KernelApplyDoubles.Replace(services);
        services.AddPostgresAssetMutationBatchApplier(ConnectionString);
        services.AddServerAssetMutationApply(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Relay_AppliesToTheCatalogNamedByTheNewKey()
    {
        var configuration = Configuration(
            (AssetCatalogConfiguration.InstanceIdKey, " east "),
            (AssetCatalogConfiguration.LegacyInstanceIdKey, "west"));
        await using var provider = RelayProvider(configuration, new CapturingLoggerProvider());

        var act = () => provider.GetRequiredService<IIntegrationEventPublisher>().PublishAsync(Envelope(Batch("default")));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*'default'*'east'*");
    }

    [Fact]
    public async Task Relay_FallsBackToTheLegacyKey_WhenOnlyItIsSet_AndLogsADeprecationWarning()
    {
        var logs = new CapturingLoggerProvider();
        var configuration = Configuration((AssetCatalogConfiguration.LegacyInstanceIdKey, " west "));
        await using var provider = RelayProvider(configuration, logs);

        var act = () => provider.GetRequiredService<IIntegrationEventPublisher>().PublishAsync(Envelope(Batch("default")));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*'default'*'west'*");
        logs.Entries.Should().Contain(e => e.EventId.Id == 3570 && e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Relay_UsingTheNewKey_LogsNoDeprecationWarning()
    {
        var logs = new CapturingLoggerProvider();
        var configuration = Configuration((AssetCatalogConfiguration.InstanceIdKey, "east"));
        await using var provider = RelayProvider(configuration, logs);

        provider.GetRequiredService<IIntegrationEventPublisher>().Should().BeOfType<InProcessIntegrationEventPublisher>();

        logs.Entries.Should().NotContain(e => e.EventId.Id == 3570);
    }

    [Theory]
    [InlineData("Kafka")]
    [InlineData("ServiceBus")]
    public void AddServerAssetMutationApply_WithABrokerButNoTopic_RegistersNoConsumer_AndNoInProcessRelay(string transport)
    {
        var configuration = Configuration((WorkflowMessagingHostExtensions.OutboxTransportKey, transport));
        var services = new ServiceCollection();
        services.AddServerWorkflowMessaging(configuration);
        var before = services.Select(d => (d.ServiceType, d.ImplementationType)).ToList();

        services.AddServerAssetMutationApply(configuration);

        services.Should().NotContain(d => d.ServiceType == typeof(InProcessIntegrationRoute));
        services.Should().NotContain(d => d.ServiceType == typeof(IIntegrationEventHandler<AssetMutationBatchRequestedEvent>));
        services.Should().NotContain(d => d.ServiceType == typeof(IAssetMutationBatchApplier));
        services.Select(d => (d.ServiceType, d.ImplementationType)).Where(d => !before.Contains(d)).Select(d => d.ServiceType)
            .Should().OnlyContain(type => type == typeof(ITenantOrganizationScope) || type == typeof(IWorkflowUnitOfWork) || type == typeof(KernelAssetMutationApplier),
                "with no consumer to run, only the handler's collaborators are registered");
    }

    [Fact]
    public void AddServerAssetMutationApply_WithKafkaAndATopic_RegistersTheNamedBrokerConsumer_NotTheInProcessRelay()
    {
        var configuration = Configuration(
            (WorkflowMessagingHostExtensions.OutboxTransportKey, "Kafka"),
            ("Workflow:Kafka:BootstrapServers", "localhost:9092"),
            ("WorkflowKafkaConsumer:Consumers:AssetMutationApply:TopicName", "geoassets.asset-mutations"));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_tracer);
        services.AddSingleton(_metrics);
        services.AddServerWorkflowMessaging(configuration);
        var hostedBefore = services.Count(d => d.ServiceType == typeof(IHostedService));

        services.AddServerAssetMutationApply(configuration);

        services.Count(d => d.ServiceType == typeof(IHostedService)).Should().Be(hostedBefore + 1, "one named consumer on the broker topic");
        services.Should().NotContain(d => d.ServiceType == typeof(InProcessIntegrationRoute));
        services.Should().Contain(d => d.ServiceType == typeof(IIntegrationEventHandler<AssetMutationBatchRequestedEvent>)
            && d.ImplementationType == typeof(AssetMutationBatchApplyHandler));
    }

    [Fact]
    public async Task OnADistributorSilo_TheBrokerConsumer_AppliesOnlyTheBatchesAddressedToItsTenantDomain_AndRepliesToThem()
    {
        // ADR-003 D5 (XD01-521): a silo is a kernel whose catalog instance id is its tenant domain, reading the shared topic
        // in a group of its own — so it sees every batch, and its fence keeps the kernel's and the other silos' batches out.
        var configuration = Configuration(
            (WorkflowMessagingHostExtensions.OutboxTransportKey, "Kafka"),
            (AssetCatalogConfiguration.InstanceIdKey, "coelba.local"),
            ("WorkflowKafkaConsumer:TopicName", "geoassets.events"),
            ("WorkflowKafkaConsumer:GroupId", "geoassets-silo-coelba"));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton(_tracer);
        services.AddSingleton(_metrics);
        services.AddServerWorkflowMessaging(configuration);
        var doubles = KernelApplyDoubles.Replace(services);
        var applier = new StubApplier();
        services.AddSingleton<IAssetMutationBatchApplier>(applier);
        services.AddServerAssetMutationApply(configuration);
        await using var provider = services.BuildServiceProvider();
        var consumer = provider.GetServices<IHostedService>()
            .OfType<KafkaIntegrationEventConsumer<AssetMutationBatchRequestedEvent>>().Single();
        var own = Batch("coelba.local");

        (await consumer.ProcessEnvelopeAsync(Envelope(Batch("default")), CancellationToken.None)).Should().BeFalse("the kernel's batch");
        (await consumer.ProcessEnvelopeAsync(Envelope(Batch("cemar.local")), CancellationToken.None)).Should().BeFalse("another silo's batch");
        await consumer.ProcessEnvelopeAsync(Envelope(own), CancellationToken.None);

        applier.Received.Should().ContainSingle().Which.BatchId.Should().Be(own.BatchId);
        var reply = doubles.Outbox.Messages.Should().ContainSingle().Subject;
        reply.MessageType.Should().Be(IntegrationEventTypes.AssetMutationBatchAppliedV1);
        reply.CatalogInstanceId.Should().Be("coelba.local", "the reply names the catalog that applied it");
        var options = (KafkaConsumerOptions)consumer.GetType()
            .GetField("_options", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(consumer)!;
        options.GroupId.Should().Be($"geoassets-silo-coelba.{AssetMutationBatchApplyHandler.ConsumerKey}",
            "a silo sharing the kernel's group would split the topic's partitions with it, and each would fence away the other's batches");
        options.TargetCatalogInstanceId.Should().Be("coelba.local");
    }

    [Fact]
    public void AddServerAssetMutationApply_InvalidArguments_Throw()
    {
        ((Action)(() => AssetMutationApplyHostExtensions.AddServerAssetMutationApply(null!, Configuration())))
            .Should().Throw<ArgumentNullException>();
        ((Action)(() => new ServiceCollection().AddServerAssetMutationApply(null!)))
            .Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(null, OrderOccupancyOptions.DefaultCatalogInstanceId)]
    [InlineData("  ", OrderOccupancyOptions.DefaultCatalogInstanceId)]
    [InlineData(" west ", "west")]
    public void CatalogInstanceId_IsTheTrimmedSetting_OrTheDefault(string? configured, string expected)
    {
        OrderOccupancyHostExtensions.CatalogInstanceId(Configuration((OrderOccupancyHostExtensions.CatalogInstanceIdKey, configured)))
            .Should().Be(expected);
        ((Action)(() => OrderOccupancyHostExtensions.CatalogInstanceId(null!))).Should().Throw<ArgumentNullException>();
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<(EventId EventId, LogLevel Level)> _entries = [];

        public IReadOnlyList<(EventId EventId, LogLevel Level)> Entries
        {
            get
            {
                lock (_entries) return [.. _entries];
            }
        }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner._entries) owner._entries.Add((eventId, logLevel));
            }
        }
    }

    private sealed class StubApplier : IAssetMutationBatchApplier
    {
        public List<AssetMutationBatchRequestedEvent> Received { get; } = [];

        public Exception? Failure { get; init; }

        public Action? OnApply { get; init; }

        public Task<AssetBatchAppliedEvent> ApplyAsync(AssetMutationBatchRequestedEvent batch, CancellationToken ct)
        {
            OnApply?.Invoke();
            if (Failure is not null)
                return Task.FromException<AssetBatchAppliedEvent>(Failure);

            Received.Add(batch);
            return Task.FromResult(Applied(batch));
        }
    }
}
