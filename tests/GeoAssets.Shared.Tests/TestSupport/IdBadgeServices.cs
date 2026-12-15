using GeoAssets.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace GeoAssets.Shared.Tests.TestSupport;

/// <summary>
/// XD01-684: what any component holding a <c>CopyableIdBadge</c> or <c>EntityIdentity</c> (XD01-681) injects besides its
/// localizer — a clipboard and a clock.
/// </summary>
internal static class IdBadgeServices
{
    /// <summary>
    /// Registers a <see cref="RecordingClipboard"/> as the <see cref="IClipboardService"/> and, unless one is registered
    /// already, <paramref name="time"/> (a <see cref="FakeTimeProvider"/> when null) as the <see cref="TimeProvider"/>.
    /// </summary>
    public static RecordingClipboard AddIdBadgeServices(this IServiceCollection services, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var clipboard = new RecordingClipboard();
        services.AddSingleton<IClipboardService>(clipboard);
        services.TryAddSingleton(time ?? new FakeTimeProvider());
        return clipboard;
    }
}
