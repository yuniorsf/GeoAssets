namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-645: how an inspection of a completed field-work order ended.</summary>
public enum FieldWorkInspectionResult
{
    /// <summary>Inspected: its US lines are posted to the contractor's ledger.</summary>
    Inspected,

    /// <summary>The order changed since it was read (409): reload and retry.</summary>
    Stale,

    /// <summary>Refused (400): not Completed (already inspected, XD01-625), or a BoQ item the catalog doesn't hold.</summary>
    Refused,

    /// <summary>The order is gone or not the caller's organization's (404).</summary>
    NotFound,
}
