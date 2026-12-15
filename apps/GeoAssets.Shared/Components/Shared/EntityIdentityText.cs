namespace GeoAssets.Shared.Components.Shared;

/// <summary>
/// What an <see cref="EntityIdentity"/> of an actor is given (XD01-684) when a record holds a raw reference — a user id, a
/// service name such as <c>bss-webhook</c>, an email — next to the name the server resolved for it: the name, else the raw
/// value when it is not a GUID (it is then the label, and no badge repeats it), else nothing — the fallback text and the
/// id's badge stand in.
/// </summary>
internal static class EntityIdentityText
{
    /// <summary>The label: <paramref name="name"/>, else <paramref name="raw"/> when it is not a GUID, else null.</summary>
    public static string? Label(string? name, string? raw) =>
        !string.IsNullOrWhiteSpace(name) ? name
        : string.IsNullOrWhiteSpace(raw) || Guid.TryParse(raw, out _) ? null
        : raw;

    /// <summary>The badge's id: <paramref name="raw"/>, unless it is already shown as the label.</summary>
    public static string? Id(string? name, string? raw) =>
        string.IsNullOrWhiteSpace(name) && !Guid.TryParse(raw, out _) ? null : raw;
}
