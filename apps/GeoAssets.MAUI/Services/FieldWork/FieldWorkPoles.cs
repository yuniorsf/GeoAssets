using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.NeutralOperator.Application.Occupancy;

namespace GeoAssets.MAUI.Services.FieldWork;

/// <summary>
/// XD01-642: whether a feature is a pole a census can be taken on — its asset type carries the
/// <see cref="OccupancyAssetTypeRoles.OccupiableSupport"/> role in the active provider's catalog.
/// </summary>
internal static class FieldWorkPoles
{
    public static bool IsPole(IAssetProvider assets, GeoFeature feature)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(feature);

        return Guid.TryParse(feature.Properties.AssetTypeId, out var assetTypeId)
            && assets.GetAssetTypesWithRole(OccupancyAssetTypeRoles.OccupiableSupport).Any(t => t.Id == assetTypeId);
    }
}
