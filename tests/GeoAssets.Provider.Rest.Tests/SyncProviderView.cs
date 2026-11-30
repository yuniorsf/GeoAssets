using GeoAssets.Core.Interfaces;

namespace GeoAssets.Provider.Rest.Tests;

internal static class SyncProviderView
{
    /// <summary>
    /// The entry seen through its synchronous <see cref="IAssetProvider"/> surface (XD01-494): <c>GetById</c> answers what
    /// is held here and <c>Add</c>/<c>Update</c>/<c>Delete</c> are the fire-and-forget writes — not the confirmed
    /// <c>GetByIdAsync</c>/<c>AddAsync</c>/… a test of those very synchronous members means to bypass.
    /// </summary>
    public static IAssetProvider AsSync(this RestAssetProvider provider) => provider;
}
