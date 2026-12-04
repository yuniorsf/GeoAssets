namespace GeoAssets.Shared.Interfaces;

/// <summary>
/// Whether the host has loaded the server's order types into its <c>OrderTypeRegistry</c> (XD01-568). A failed load
/// leaves the built-in defaults and must never stop the client: the host retries in the background, and the service-order
/// UI asks again when it opens (<see cref="EnsureLoadedAsync"/>) and tells the user the list may be incomplete
/// (<c>OrderTypeCatalogNotice</c>). Optional: a host without one (MAUI) shows no notice.
/// </summary>
public interface IOrderTypeCatalogState
{
    /// <summary>Where the load stands.</summary>
    OrderTypeCatalogStatus Status { get; }

    /// <summary>Raised whenever <see cref="Status"/> changes, from whatever thread the load ran on.</summary>
    event Action? StatusChanged;

    /// <summary>
    /// Loads the server's order types now unless they already are; never throws for a failed load (the outcome is
    /// <see cref="Status"/>). Throws <see cref="OperationCanceledException"/> only when <paramref name="ct"/> is cancelled.
    /// </summary>
    Task EnsureLoadedAsync(CancellationToken ct);
}
