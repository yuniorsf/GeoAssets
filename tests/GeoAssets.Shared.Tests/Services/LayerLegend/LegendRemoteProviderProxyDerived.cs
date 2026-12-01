namespace GeoAssets.Shared.Tests.Services.LayerLegend;

// DispatchProxy needs an unsealed base; this is the only subtype of LegendRemoteProviderProxy in the assembly (as
// GeoAssets.Server.Tests' NeverCalledProxyDerived).
internal sealed class LegendRemoteProviderProxyDerived : LegendRemoteProviderProxy;
