namespace GeoAssets.Workflow.Targets;

/// <summary>
/// Thrown by an <see cref="ISourceAssetTypeReader"/> (XD01-566) when the catalog of an order's source cannot serve its asset
/// types now: the kernel or the silo (or the gateway in front of it) is unreachable, refused the call or failed, or the host
/// cannot reach that source at all. Nothing was decided; the caller may retry.
/// </summary>
public sealed class SourceAssetTypesUnavailableException : InvalidOperationException
{
    public SourceAssetTypesUnavailableException()
    {
    }

    public SourceAssetTypesUnavailableException(string message) : base(message)
    {
    }

    public SourceAssetTypesUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
