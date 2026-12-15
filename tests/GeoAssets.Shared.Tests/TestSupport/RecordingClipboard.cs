using GeoAssets.Shared.Services;

namespace GeoAssets.Shared.Tests.TestSupport;

/// <summary>An <see cref="IClipboardService"/> that takes every copy and records it.</summary>
internal sealed class RecordingClipboard : IClipboardService
{
    public List<string> Copied { get; } = [];

    public Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken = default)
    {
        Copied.Add(text);
        return Task.FromResult(true);
    }
}
