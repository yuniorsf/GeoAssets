using GeoAssets.Identity.Authorization.Models;

namespace GeoAssets.Identity.Authorization.Services;

/// <summary>Wire shape for a <c>PendingInvitation</c> row (XD01-69).</summary>
public sealed record PendingInvitationDto(
    Guid             Id,
    string           Email,
    string           ExternalObjectId,
    Guid             InvitedByUserId,
    DateTime         InvitedAt,
    DateTime?        RedeemedAt,
    InvitationStatus Status)
{
    /// <summary>The display name of <see cref="InvitedByUserId"/>, resolved by the route that serves the invitation (XD01-682).</summary>
    public string? InvitedByDisplayName { get; init; }
}
