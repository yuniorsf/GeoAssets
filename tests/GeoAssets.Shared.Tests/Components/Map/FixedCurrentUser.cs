using GeoAssets.Identity.Authentication;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>An <see cref="ICurrentUserAccessor"/> answering one signed-in user, <paramref name="objectId"/>.</summary>
internal sealed class FixedCurrentUser(string objectId) : ICurrentUserAccessor
{
    public CurrentUser? GetCurrentUser() => new(objectId, $"{objectId}@example.test", objectId, []);
}
