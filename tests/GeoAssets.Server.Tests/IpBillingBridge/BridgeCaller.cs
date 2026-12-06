namespace GeoAssets.Server.Tests.IpBillingBridge;

/// <summary>
/// Who a bearer token is, as the stand-in kernel and the IpBilling host's stand-in token validation both read it.
/// <paramref name="KernelRefusesAsMismatched"/>: the kernel refuses the caller on every route with <c>403
/// organization.mismatch</c>, as the kernel's <c>UseCallerMembershipOrganization</c> does for a token naming another
/// organization than the identity record (XD01-492).
/// </summary>
internal sealed record BridgeCaller(
    string Subject, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions, bool KernelAcceptsToken = true, bool KernelRefusesAsMismatched = false);
