namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-655: the permissions FieldService's financial routes require, evaluated against the kernel's answer for the caller
/// (<c>AddKernelIdentity</c> + <c>AddGeoPermissionPolicies</c>, as IpBilling and NeutralOperator do). The device routes the
/// technicians use (field-work transitions, photos, sync, FTTH) act under the order's grant and require none of them.
/// </summary>
internal static class FieldServicePermissions
{
    /// <summary>Signing off work and its money: the inspection that posts US lines, the US catalog's writes, the ledger's writes.</summary>
    public const string Approve = "serviceorders:approve";

    /// <summary>Dispatching an order to a contractor's technician.</summary>
    public const string Assign = "serviceorders:assign";
}
