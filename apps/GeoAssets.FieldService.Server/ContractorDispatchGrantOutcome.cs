namespace GeoAssets.FieldService.Server;

/// <summary>What <see cref="ContractorDispatchGrant.For"/> found.</summary>
internal enum ContractorDispatchGrantOutcome
{
    /// <summary>One applying grant (or an organization-wide one) — the dispatch may go ahead.</summary>
    Granted,

    /// <summary>No applying grant: an administrator issues one in Contractor access first.</summary>
    NotGranted,

    /// <summary>Applying grants of different scopes: which one the order joins is not the dispatch's to guess.</summary>
    Ambiguous,
}
