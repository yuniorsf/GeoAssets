namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-645: a supervisor's sign-off of a completed field-work order — <c>POST /api/field-service/orders/{id}/inspect</c>,
/// which moves it to Inspected and posts its BoQ lines to the contractor's US ledger against the organization's catalog.
/// </summary>
public interface IFieldWorkInspectionClient
{
    Task<FieldWorkInspectionOutcome> InspectAsync(string orderId, byte[] rowVersion, CancellationToken ct = default);
}
