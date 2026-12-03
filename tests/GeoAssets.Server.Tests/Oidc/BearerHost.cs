namespace GeoAssets.Server.Tests.Oidc;

/// <summary>The hosts whose bearer validation (each its own <c>AddGeoAssetsAuthentication</c>) a test starts (XD01-544).</summary>
internal enum BearerHost
{
    Kernel,
    NeutralOperator,
    IpBilling,
}
