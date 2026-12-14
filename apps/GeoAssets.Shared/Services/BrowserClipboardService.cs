using Microsoft.JSInterop;

namespace GeoAssets.Shared.Services;

/// <summary>
/// <see cref="IClipboardService"/> over <c>GeoAssets.copyText</c> in <c>geoassets.js</c>
/// (<c>navigator.clipboard.writeText</c>, else a hidden textarea and <c>execCommand('copy')</c>).
/// Registered by <see cref="PanelStateServiceExtensions.AddGeoAssetsPanelState"/> unless the host registered its own.
/// </summary>
public sealed class BrowserClipboardService(IJSRuntime jsRuntime) : IClipboardService
{
    public async Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        try
        {
            return await jsRuntime.InvokeAsync<bool>("GeoAssets.copyText", cancellationToken, text);
        }
        catch (JSException)
        {
            return false;
        }
        catch (JSDisconnectedException)
        {
            return false;
        }
    }
}
