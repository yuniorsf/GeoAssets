using GeoAssets.Identity.Directory;

namespace GeoAssets.Server.Tests.DisplayNames;

/// <summary>
/// An <see cref="IIdentityDisplayNameDirectory"/> over fixed names that records every request it answers (XD01-682), so a test
/// can prove a whole response was resolved in one call. Unknown ids — non-GUID actors included — are simply not named.
/// </summary>
internal sealed class RecordingDisplayNameDirectory(
    IReadOnlyDictionary<string, string>? users = null, IReadOnlyDictionary<Guid, string>? organizations = null)
    : IIdentityDisplayNameDirectory
{
    public List<IdentityDisplayNameRequest> Requests { get; } = [];

    public Task<IdentityDisplayNames> ResolveAsync(IdentityDisplayNameRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Requests.Add(request);

        var userNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in request.UserIds)
        {
            var name = users?.FirstOrDefault(u => string.Equals(u.Key, id, StringComparison.OrdinalIgnoreCase)).Value;
            if (name is not null) userNames[id] = name;
        }

        var organizationNames = new Dictionary<Guid, string>();
        foreach (var id in request.OrganizationIds)
        {
            if (organizations?.TryGetValue(id, out var name) == true) organizationNames[id] = name;
        }

        return Task.FromResult(new IdentityDisplayNames(userNames, organizationNames));
    }
}
