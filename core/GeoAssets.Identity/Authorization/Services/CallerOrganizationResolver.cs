namespace GeoAssets.Identity.Authorization.Services;

/// <summary>Reads it from the request's <see cref="AuthorizationContext"/>, which resolved it once.</summary>
public sealed class CallerOrganizationResolver(IGeoAuthorizationService authorizationService) : ICallerOrganizationResolver
{
    public async Task<CallerOrganization> ResolveAsync(CancellationToken ct = default)
    {
        var context = await authorizationService.GetAuthorizationContextAsync(ct).ConfigureAwait(false);
        return context.Organization;
    }
}
