namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-650: a contractor a field-work order may be dispatched to, with its technicians.</summary>
public sealed record ContractorDispatchOption(Guid OrganizationId, string Name, IReadOnlyList<TechnicianOption> Technicians);
