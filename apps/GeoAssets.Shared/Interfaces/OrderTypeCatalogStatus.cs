namespace GeoAssets.Shared.Interfaces;

/// <summary>The state <see cref="IOrderTypeCatalogState.Status"/> reports.</summary>
public enum OrderTypeCatalogStatus
{
    /// <summary>Not loaded yet, and no load has failed: before the first attempt, or while waiting for sign-in.</summary>
    Pending,

    /// <summary>The server's order types are in the registry.</summary>
    Loaded,

    /// <summary>The last load failed (a service down or unreachable, a refused token, an invalid answer): only the
    /// built-in order types are offered until a retry succeeds — with the reachable sources' too when only some failed
    /// (<see cref="IOrderTypeCatalogState.UnavailableSources"/>, XD01-578).</summary>
    Unavailable,
}
