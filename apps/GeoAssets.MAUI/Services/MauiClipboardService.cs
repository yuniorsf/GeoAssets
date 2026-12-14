using GeoAssets.Shared.Services;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace GeoAssets.MAUI.Services;

/// <summary>
/// The app's <see cref="IClipboardService"/> (XD01-681): the copyable ID badges write to the platform clipboard
/// (<see cref="Clipboard.Default"/>) instead of the web view's, which a device may refuse to script.
/// </summary>
internal sealed class MauiClipboardService(IClipboard clipboard) : IClipboardService
{
    public async Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        cancellationToken.ThrowIfCancellationRequested();
        await clipboard.SetTextAsync(text).ConfigureAwait(true);
        return true;
    }
}
