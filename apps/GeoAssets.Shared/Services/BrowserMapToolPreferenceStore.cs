using GeoAssets.Shared.Interfaces;
using Microsoft.JSInterop;

namespace GeoAssets.Shared.Services;

/// <summary>
/// <see cref="IMapToolPreferenceStore"/> over the browser's <c>localStorage</c> (XD01-687). Registered by
/// <see cref="PanelStateServiceExtensions.AddGeoAssetsPanelState"/> unless the host registered its own (MAUI: its
/// preferences). Storage the page may not use (private mode, a full quota, a disconnected circuit) reads as nothing and
/// drops writes.
/// </summary>
public sealed class BrowserMapToolPreferenceStore(IJSRuntime jsRuntime) : IMapToolPreferenceStore
{
    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        try
        {
            return await jsRuntime.InvokeAsync<string?>("localStorage.getItem", cancellationToken, key);
        }
        catch (JSException)
        {
            return null;
        }
        catch (JSDisconnectedException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        try
        {
            await jsRuntime.InvokeVoidAsync("localStorage.setItem", cancellationToken, key, value);
        }
        catch (JSException)
        {
        }
        catch (JSDisconnectedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }
}
