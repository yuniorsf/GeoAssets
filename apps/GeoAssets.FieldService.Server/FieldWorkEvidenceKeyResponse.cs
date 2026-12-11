namespace GeoAssets.FieldService.Server;

/// <summary>XD01-652: an order's evidence key, which the device signs that order's photos with.</summary>
internal sealed record FieldWorkEvidenceKeyResponse(string ServiceOrderId, string Key);
