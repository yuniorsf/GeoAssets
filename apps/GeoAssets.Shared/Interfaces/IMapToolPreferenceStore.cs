namespace GeoAssets.Shared.Interfaces;

/// <summary>
/// Where the map tool bar keeps its remembered choices on this device (XD01-687): the Web in the browser's local storage
/// (<c>BrowserMapToolPreferenceStore</c>), MAUI in the app's preferences. A store never throws: a value it cannot read is
/// <c>null</c>, a value it cannot write is dropped.
/// </summary>
public interface IMapToolPreferenceStore
{
    /// <summary>The value stored under <paramref name="key"/>, or <c>null</c>.</summary>
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Stores <paramref name="value"/> under <paramref name="key"/>.</summary>
    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);
}
