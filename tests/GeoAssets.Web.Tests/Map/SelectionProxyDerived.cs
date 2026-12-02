namespace GeoAssets.Web.Tests.Map;

// DispatchProxy needs an unsealed base; this is its only subtype in the assembly.
internal sealed class SelectionProxyDerived : SelectionProxy;
