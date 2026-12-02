namespace GeoAssets.Workflow.Orders;

/// <summary>
/// Thrown when a service order is created with a feature source it may not have (ADR-003 D1, XD01-519). <see cref="Code"/>
/// says why, one of <see cref="ServiceOrderSource"/>'s codes. See <see cref="ServiceOrderSource.ForCreation"/> for the rules.
/// </summary>
public sealed class ServiceOrderSourceException : Exception
{
    /// <summary>The order the creation was refused on; null when not known.</summary>
    public string? OrderId { get; }

    /// <summary>
    /// <see cref="ServiceOrderSource.InvalidCode"/>, <see cref="ServiceOrderSource.UnsupportedCode"/> or
    /// <see cref="ServiceOrderSource.NotOwnedCode"/>; empty when not known.
    /// </summary>
    public string Code { get; } = string.Empty;

    /// <summary>The source the order named; null when not known.</summary>
    public string? SourceTenantDomain { get; }

    public ServiceOrderSourceException(string orderId, string code, string? sourceTenantDomain, string message) : base(message)
    {
        OrderId = orderId;
        Code = code;
        SourceTenantDomain = sourceTenantDomain;
    }

    public ServiceOrderSourceException()
    {
    }

    public ServiceOrderSourceException(string message) : base(message)
    {
    }

    public ServiceOrderSourceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
