using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Services;

/// <summary>What <see cref="MapInteropService"/> logs about <see cref="MapLibreOptions.IconOrigins"/> (XD01-509).</summary>
internal static partial class IconOriginLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "MapInterop:MapLibre:IconOrigins: '{Entry}' is not an origin (scheme://host[:port], no path or wildcard) — ignored")]
    public static partial void InvalidIconOrigin(this ILogger logger, string entry);
}
