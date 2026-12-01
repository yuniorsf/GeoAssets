using GeoAssets.Core.Classification;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// Asks a GeoAssets server (the kernel, or a distributor silo through the gateway) for the class breaks of one asset type's
/// attribute — <c>POST {baseAddress}asset-types/{assetTypeId}/classify</c> (XD01-502), for the style drawer's classification
/// wizard (XD01-506).
/// </summary>
public interface IAttributeClassificationClient
{
    /// <summary>
    /// Classifies <paramref name="request"/> over <paramref name="assetTypeId"/>'s features on the server at
    /// <paramref name="baseAddress"/> (the REST provider's <c>…/api/geoassets/</c>), sending
    /// <see cref="Core.Providers.TenantDomain.Header"/> = <paramref name="tenantDomain"/> for a silo. Never throws for a refusal
    /// or an unreachable server — the outcome says why; a cancellation is thrown.
    /// </summary>
    Task<AttributeClassificationOutcome> ClassifyAsync(
        Uri baseAddress, string? tenantDomain, Guid assetTypeId, AttributeClassificationRequest request, CancellationToken ct);
}
