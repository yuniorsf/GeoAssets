using GeoAssets.Core.Classification;
using GeoAssets.Shared.Services.LayerStyle;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>An <see cref="IAttributeClassificationClient"/> answering <see cref="Respond"/> and recording each call (XD01-506).</summary>
internal sealed class FakeClassificationClient : IAttributeClassificationClient
{
    public List<(Uri BaseAddress, string? TenantDomain, Guid AssetTypeId, AttributeClassificationRequest Request, CancellationToken Ct)> Calls { get; } = [];

    /// <summary>What each call answers (it may throw).</summary>
    public Func<AttributeClassificationOutcome> Respond { get; set; } =
        () => AttributeClassificationOutcome.Failed(AttributeClassificationFailure.Failed);

    public Task<AttributeClassificationOutcome> ClassifyAsync(
        Uri baseAddress, string? tenantDomain, Guid assetTypeId, AttributeClassificationRequest request, CancellationToken ct)
    {
        Calls.Add((baseAddress, tenantDomain, assetTypeId, request, ct));
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Respond());
    }
}
