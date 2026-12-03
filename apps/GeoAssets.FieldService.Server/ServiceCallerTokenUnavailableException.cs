namespace GeoAssets.FieldService.Server;

/// <summary>
/// This host's <c>GeoAssets.ServiceCaller</c> token could not be acquired (XD01-560) — e.g. a wrong <c>ServiceAuth</c> client
/// secret or an unreachable CIAM authority — so the request to the kernel was never sent.
/// </summary>
internal sealed class ServiceCallerTokenUnavailableException : HttpRequestException
{
    public ServiceCallerTokenUnavailableException()
        : base("The GeoAssets.ServiceCaller token could not be acquired (ServiceAuth).")
    {
    }

    public ServiceCallerTokenUnavailableException(string message)
        : base(message)
    {
    }

    public ServiceCallerTokenUnavailableException(Exception innerException)
        : base("The GeoAssets.ServiceCaller token could not be acquired (ServiceAuth).", innerException)
    {
    }

    public ServiceCallerTokenUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
