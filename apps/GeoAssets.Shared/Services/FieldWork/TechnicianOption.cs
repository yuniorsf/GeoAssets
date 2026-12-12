namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-650: a technician a dispatch may assign — a contracted user who has signed in (so has an object id).</summary>
public sealed record TechnicianOption(string ObjectId, string DisplayName, string Email);
