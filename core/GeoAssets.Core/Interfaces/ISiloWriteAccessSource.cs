using GeoAssets.Core.Models;

namespace GeoAssets.Core.Interfaces;

/// <summary>
/// What the signed-in user may write on the distributor silo a provider reads (XD01-494): the silo's own
/// <c>GET /api/geoassets/features/write-access</c> answer (XD01-493), read when the entry connects.
/// <see cref="SiloFeatureWriteAccess.None"/> until then, and whenever the silo can't answer.
/// </summary>
public interface ISiloWriteAccessSource
{
    /// <summary>The user's write access on the silo.</summary>
    SiloFeatureWriteAccess WriteAccess { get; }

    /// <summary>Reads it from the silo again (e.g. after the user's roles or grants changed).</summary>
    Task<SiloFeatureWriteAccess> RefreshWriteAccessAsync(CancellationToken ct = default);
}
