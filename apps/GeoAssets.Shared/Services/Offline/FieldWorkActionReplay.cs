namespace GeoAssets.Shared.Services.Offline;

/// <summary>XD01-651: what one <see cref="FieldWorkActionReplayer.ReplayAsync"/> did.</summary>
public sealed record FieldWorkActionReplay(int Applied, int Failed, IReadOnlyList<string> Errors)
{
    public static readonly FieldWorkActionReplay None = new(0, 0, []);
}
