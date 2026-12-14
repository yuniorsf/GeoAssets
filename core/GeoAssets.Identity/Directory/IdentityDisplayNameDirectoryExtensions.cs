namespace GeoAssets.Identity.Directory;

/// <summary>
/// The one lookup a response makes of the identities it carries (XD01-682): the distinct, non-blank user ids (compared
/// ignoring case) and non-empty organization ids are resolved in one <see cref="IIdentityDisplayNameDirectory.ResolveAsync"/>
/// — one per <see cref="IdentityDisplayNameRequest.MaxIds"/> ids beyond that — and none at all when nothing is left.
/// </summary>
public static class IdentityDisplayNameDirectoryExtensions
{
    /// <summary>Resolves <paramref name="userIds"/> and <paramref name="organizationIds"/>, skipping blanks and duplicates.</summary>
    public static async Task<IdentityDisplayNames> ResolveDistinctAsync(
        this IIdentityDisplayNameDirectory directory,
        IEnumerable<string?> userIds,
        IEnumerable<Guid?> organizationIds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(userIds);
        ArgumentNullException.ThrowIfNull(organizationIds);

        var users = userIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var organizations = organizationIds
            .Where(id => id is { } value && value != Guid.Empty)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
        if (users.Count == 0 && organizations.Count == 0)
            return IdentityDisplayNames.Empty;

        const int max = IdentityDisplayNameRequest.MaxIds;
        if (users.Count <= max && organizations.Count <= max)
            return await directory.ResolveAsync(new IdentityDisplayNameRequest(users, organizations), ct).ConfigureAwait(false);

        var userNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var organizationNames = new Dictionary<Guid, string>();
        var chunks = Math.Max(ChunkCount(users.Count), ChunkCount(organizations.Count));
        for (var chunk = 0; chunk < chunks; chunk++)
        {
            var request = new IdentityDisplayNameRequest(
                [.. users.Skip(chunk * max).Take(max)], [.. organizations.Skip(chunk * max).Take(max)]);
            var names = await directory.ResolveAsync(request, ct).ConfigureAwait(false);
            foreach (var (id, name) in names.Users)
                userNames[id] = name;
            foreach (var (id, name) in names.Organizations)
                organizationNames[id] = name;
        }

        return new IdentityDisplayNames(userNames, organizationNames);

        static int ChunkCount(int count) => (count + max - 1) / max;
    }
}
