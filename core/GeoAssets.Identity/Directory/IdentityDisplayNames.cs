namespace GeoAssets.Identity.Directory;

/// <summary>
/// The display names an <see cref="IIdentityDisplayNameDirectory"/> resolved (XD01-682): <see cref="Users"/> keyed by the
/// user id as it was asked for (compared ignoring case), each the user's display name, else e-mail;
/// <see cref="Organizations"/> each the organization's name. An id it could not resolve is simply absent.
/// </summary>
public sealed record IdentityDisplayNames(
    IReadOnlyDictionary<string, string> Users,
    IReadOnlyDictionary<Guid, string> Organizations)
{
    /// <summary>No names: what a directory answers when it resolves nothing.</summary>
    public static IdentityDisplayNames Empty { get; } = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<Guid, string>());

    /// <summary>The name of <paramref name="userId"/>; <see langword="null"/> for a null, blank or unresolved id.</summary>
    public string? UserName(string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return null;

        if (Users.TryGetValue(userId, out var name))
            return name;

        foreach (var (key, value) in Users)
        {
            if (string.Equals(key, userId, StringComparison.OrdinalIgnoreCase))
                return value;
        }

        return null;
    }

    /// <summary>The name of <paramref name="organizationId"/>; <see langword="null"/> for a null, empty or unresolved id.</summary>
    public string? OrganizationName(Guid? organizationId)
        => organizationId is { } id && id != Guid.Empty && Organizations.TryGetValue(id, out var name) ? name : null;
}
