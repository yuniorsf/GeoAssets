namespace GeoAssets.FieldService.Server.Tests.CallerOrganization;

/// <summary>
/// Who a bearer token is (XD01-579): the user the kernel records — <see cref="UserId"/>, a member of
/// <see cref="RecordedOrganization"/> — and what the token itself states.
/// </summary>
internal sealed record KernelCaller(Guid UserId, Guid RecordedOrganization)
{
    /// <summary>The organization claim the token carries; <c>null</c> = none, as an Entra CIAM token.</summary>
    public Guid? TokenOrganization { get; init; }

    /// <summary>
    /// Whether the kernel refuses this token as naming another organization than the identity record — its
    /// <c>403 organization.mismatch</c> (XD01-492), as a kernel that maps the token's organization claim answers.
    /// </summary>
    public bool KernelRefusesAsMismatched { get; init; }

    /// <summary>Whether the token is an app-only <c>GeoAssets.ServiceCaller</c> token.</summary>
    public bool IsServiceCaller { get; init; }
}
