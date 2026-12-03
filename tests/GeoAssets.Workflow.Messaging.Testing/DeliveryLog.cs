using System.Collections.Concurrent;
using GeoAssets.Core.Messaging;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>
/// What a live consumer's handler was given, safe to read while the consumer's background loop writes it — the
/// <c>Recording…</c> doubles of <c>GeoAssets.Workflow.TestKit</c> are for single-threaded unit tests. Register it as a
/// singleton and <see cref="LoggingHandler{TEvent}"/> as the consumer's handler.
/// </summary>
public sealed class DeliveryLog<TEvent>
    where TEvent : notnull
{
    private readonly ConcurrentQueue<Delivery<TEvent>> _handled = new();
    private int _attempts;

    /// <summary>Runs before a delivery is recorded as handled — e.g. throws to fail it; the argument is the 1-based attempt number across all deliveries.</summary>
    public Func<TEvent, IntegrationMessageContext, int, Task>? BeforeHandle { get; set; }

    /// <summary>Every handler call, including those <see cref="BeforeHandle"/> failed.</summary>
    public int Attempts => Volatile.Read(ref _attempts);

    /// <summary>The deliveries the handler completed, in order.</summary>
    public IReadOnlyList<Delivery<TEvent>> Handled => [.. _handled];

    internal async Task RecordAsync(TEvent message, IntegrationMessageContext context)
    {
        var attempt = Interlocked.Increment(ref _attempts);
        if (BeforeHandle is { } before) await before(message, context, attempt);
        _handled.Enqueue(new Delivery<TEvent>(message, context));
    }
}
