namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>The transport settings of the kernel and of the NeutralOperator host on one scenario's channel.</summary>
public sealed record SagaBrokerChannel(IReadOnlyDictionary<string, string?> Kernel, IReadOnlyDictionary<string, string?> NeutralOperator);
