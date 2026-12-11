namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-641: dispatch a field-work order to <paramref name="ContractorOrganizationId"/>'s technician
/// <paramref name="TechnicianUserId"/> (their object id), under the order's <paramref name="RowVersion"/>.
/// </summary>
internal sealed record FieldWorkContractorDispatchRequest(
    Guid ContractorOrganizationId,
    string TechnicianUserId,
    byte[] RowVersion);
