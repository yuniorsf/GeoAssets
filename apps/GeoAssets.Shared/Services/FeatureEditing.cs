using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Providers;

namespace GeoAssets.Shared.Services;

/// <summary>
/// What the map's editing tools may do on the active entry, and how they read the feature they act on (XD01-495).
/// <list type="bullet">
///   <item><b>May.</b> A distributor silo's entry (<see cref="IRemoteAssetProvider.TenantDomain"/>) edits and deletes only
///   as far as its write access allows (<see cref="ISiloWriteAccessSource"/>, read when it connects): without it the
///   silo stays read-only — no draw toolbar, no save, no delete. Every other entry as before.</item>
///   <item><b>Read.</b> A feature the entry doesn't hold — a silo's, drawn from its tiles or a bounded page — is read whole
///   by id from its server (<see cref="IRemoteFeatureReader"/>) before it is selected, edited or deleted.</item>
/// </list>
/// </summary>
public static class FeatureEditing
{
    /// <summary>Whether the tools may create or update features on <paramref name="provider"/>.</summary>
    public static bool CanEdit(IAssetProvider provider) => Access(provider)?.Edit.Granted ?? true;

    /// <summary>Whether the tools may delete features on <paramref name="provider"/>.</summary>
    public static bool CanDelete(IAssetProvider provider) => Access(provider)?.Delete.Granted ?? true;

    /// <summary>The feature <paramref name="id"/>: the one <paramref name="provider"/> holds, else its server's; null when neither has it.</summary>
    public static async Task<GeoFeature?> FindAsync(IAssetProvider provider, string id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (string.IsNullOrEmpty(id)) return null;
        if (provider.GetById(id) is { } held) return held;
        return provider.UnwrapToConcrete() is IRemoteFeatureReader remote
            ? await remote.GetByIdAsync(id, ct).ConfigureAwait(true)
            : null;
    }

    /// <summary>The write access of a silo's entry; null for any other entry.</summary>
    private static SiloFeatureWriteAccess? Access(IAssetProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var concrete = provider.UnwrapToConcrete();
        return concrete is IRemoteAssetProvider { TenantDomain: not null } && concrete is ISiloWriteAccessSource source
            ? source.WriteAccess
            : null;
    }
}
