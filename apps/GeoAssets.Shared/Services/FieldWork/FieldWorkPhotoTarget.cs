namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-653: what a photo is evidence of — a field-work gating <see cref="Stage"/> (Before/During/After) of a BoQ
/// <see cref="ItemCode"/> (XD01-652), or a FTTH drop-install evidence <see cref="Slot"/>. Never both.
/// </summary>
public sealed record FieldWorkPhotoTarget(string? Stage, string? ItemCode, string? Slot)
{
    public static FieldWorkPhotoTarget ForStage(string stage, string itemCode) => new(stage, itemCode, null);

    public static FieldWorkPhotoTarget ForSlot(string slot) => new(null, null, slot);

    /// <summary>The target a staged photo names, or null when it names neither a stage with its item nor a slot.</summary>
    public static FieldWorkPhotoTarget? Of(string? stage, string? itemCode, string? slot) =>
        !string.IsNullOrEmpty(slot) ? ForSlot(slot)
        : !string.IsNullOrEmpty(stage) && !string.IsNullOrEmpty(itemCode) ? ForStage(stage, itemCode)
        : null;

    public override string ToString() => Slot ?? $"{Stage} {ItemCode}";
}
