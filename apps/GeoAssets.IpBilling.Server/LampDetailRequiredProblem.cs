using GeoAssets.IpBilling.Calculation;

namespace GeoAssets.IpBilling.Server;

/// <summary>
/// 422 body of the Fiscalização/Ofício <c>/validate</c> routes when the order's competência is at
/// or after its Distribuidora's lamp-detail-required-from competência and some lines carry no lamp
/// type and wattage (XD01-320): <c>code</c> is <c>lamp-detail-required</c>. Nothing was posted;
/// the order must be re-uploaded with lamp detail.
/// </summary>
internal sealed record LampDetailRequiredProblem(
    string Code, string Message, string RequiredFrom, IReadOnlyList<InspectionLampDetailMissing> Missing)
{
    public static LampDetailRequiredProblem From(InspectionLampDetailRequiredException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return new LampDetailRequiredProblem("lamp-detail-required", ex.Message, ex.RequiredFrom, ex.Missing);
    }
}
