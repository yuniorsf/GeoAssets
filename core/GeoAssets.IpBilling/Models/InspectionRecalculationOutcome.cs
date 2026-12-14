namespace GeoAssets.IpBilling.Models;

/// <summary>What a recalculation run did to one Fiscalização/Ofício posting (XD01-320).</summary>
public enum InspectionRecalculationOutcome
{
    /// <summary>The kWh changed: the difference was posted to the posting's competência.</summary>
    Applied = 0,

    /// <summary>A later Levantamento (Set) or manual (Overwrite) posting replaced the competência's
    /// figure, so it no longer contains this posting's delta: the ledger was left unchanged.</summary>
    Superseded = 1,

    /// <summary>The kWh did not change: nothing was posted.</summary>
    Unchanged = 2,
}
