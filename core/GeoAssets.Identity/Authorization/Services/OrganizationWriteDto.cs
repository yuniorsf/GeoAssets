namespace GeoAssets.Identity.Authorization.Services;

/// <summary>Admin write payload for an organization (XD01-128).</summary>
/// <param name="Id">
/// The id to create the organization with (XD01-518, ADR-003 D4): a distributor has one organization id in the kernel and in
/// its silo, so its silo is provisioned with the kernel's. Honoured only on create and only for a
/// <c>GeoAssets.ServiceCaller</c>; <c>null</c> (the default, and what the admin UI sends) mints a new one. Ignored on update.
/// </param>
public sealed record OrganizationWriteDto(
    string  Name,
    string  Slug,
    string? Description,
    bool    IsActive,
    Guid?   Id = null);
