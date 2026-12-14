namespace GeoAssets.Identity.Authorization.Services;

public sealed record UserDetailDto(
    Guid                  Id,
    string                Email,
    string                DisplayName,
    bool                  IsActive,
    Guid?                 OrganizationId,
    DateTime              CreatedAt,
    DateTime?             LastLoginAt,
    IReadOnlyList<Guid>   RoleIds)
{
    /// <summary>The name of <see cref="OrganizationId"/>, resolved by the route that serves the user (XD01-682).</summary>
    public string? OrganizationName { get; init; }

    /// <summary>The names of the roles of <see cref="RoleIds"/>, in the same order (XD01-682); null when not resolved.</summary>
    public IReadOnlyList<string>? RoleNames { get; init; }
}
