namespace GeoAssets.Testing.Postgres;

/// <summary>
/// The logical databases of a GeoAssets deployment (the kernel, the NeutralOperator microservice and the distributor
/// silos), as <see cref="DatabaseRequest.LogicalName"/>s of a <see cref="PostgisDatabaseSet"/>: on the shared server each
/// is created under a name of its own per set, so parallel tests and processes never share one.
/// </summary>
public static class GeoAssetsDatabases
{
    public const string Kernel = "geoassets_kernel";
    public const string NeutralOperator = "geoassets_neutral_operator";
    public const string SiloCemar = "geoassets_silo_cemar";
    public const string SiloCoelba = "geoassets_silo_coelba";

    /// <summary>Every logical database above, kernel first.</summary>
    public static IReadOnlyList<string> All { get; } = [Kernel, NeutralOperator, SiloCemar, SiloCoelba];

    /// <summary>A request per logical database in <paramref name="logicalNames"/> (default <see cref="All"/>), each empty with PostGIS.</summary>
    public static IReadOnlyList<DatabaseRequest> Requests(params string[] logicalNames)
    {
        ArgumentNullException.ThrowIfNull(logicalNames);
        return [.. (logicalNames.Length == 0 ? All : logicalNames).Select(name => new DatabaseRequest(name))];
    }
}
