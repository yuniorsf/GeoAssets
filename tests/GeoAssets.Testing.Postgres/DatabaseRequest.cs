namespace GeoAssets.Testing.Postgres;

/// <summary>
/// One database of a <see cref="PostgisDatabaseSet"/>: its logical name (e.g. <see cref="GeoAssetsDatabases.Kernel"/>),
/// the template it is a copy of (none = empty) and, for an empty one, whether it gets the PostGIS extension.
/// </summary>
public sealed record DatabaseRequest(string LogicalName, DatabaseTemplate? Template = null, bool PostGis = true);
