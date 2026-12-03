using GeoAssets.Core.Messaging;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>One delivery a handler completed.</summary>
public sealed record Delivery<TEvent>(TEvent Message, IntegrationMessageContext Context);
