namespace GeoAssets.FieldService.FieldWork;

/// <summary>
/// XD01-652: where a field-work order's photos are kept — the FieldService database today
/// (<c>field_service.field_work_photos</c>), behind this port so they can move to object storage without touching the
/// upload route.
/// </summary>
public interface IFieldWorkPhotoStore
{
    /// <summary>The photo of <paramref name="serviceOrderId"/> whose bytes hash to <paramref name="contentHash"/>, if stored.</summary>
    Task<FieldWorkPhoto?> FindByContentHashAsync(string serviceOrderId, string contentHash, CancellationToken ct = default);

    /// <summary>Stores <paramref name="photo"/> with its <paramref name="content"/>, in whatever transaction is open.</summary>
    Task AddAsync(FieldWorkPhoto photo, ReadOnlyMemory<byte> content, CancellationToken ct = default);
}
