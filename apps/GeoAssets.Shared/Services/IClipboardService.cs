namespace GeoAssets.Shared.Services;

/// <summary>
/// Writes text to the system clipboard (XD01-681): the Web through the browser's clipboard
/// (<see cref="BrowserClipboardService"/>), MAUI through the platform's (<c>MauiClipboardService</c>).
/// </summary>
public interface IClipboardService
{
    /// <summary>Copies <paramref name="text"/>; <see langword="true"/> when the clipboard took it.</summary>
    Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken = default);
}
