namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-650: how a field-work dispatch to a contractor's technician ended.</summary>
public enum FieldWorkDispatchResult
{
    /// <summary>The order is Dispatched to the technician.</summary>
    Dispatched,

    /// <summary><c>409 field-work.contractor-not-granted</c>: the contractor holds no grant for these orders — fixed in Contractor access.</summary>
    ContractorNotGranted,

    /// <summary><c>409 field-work.contractor-grant-ambiguous</c>: the contractor's grants have different scopes — keep one in Contractor access.</summary>
    ContractorGrantAmbiguous,

    /// <summary>The order changed since it was read (another 409): reload and retry.</summary>
    Stale,

    /// <summary>The server refused the request (400), e.g. the order is no longer Scheduled or Dispatched.</summary>
    Refused,

    /// <summary>The order is gone or not the caller's organization's (404).</summary>
    NotFound,
}
