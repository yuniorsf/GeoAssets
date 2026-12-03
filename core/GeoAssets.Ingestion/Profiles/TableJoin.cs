namespace GeoAssets.Ingestion.Profiles;

/// <summary>
/// XD01-455: a table the source joins onto a layer's records: the record's <see cref="LocalField"/> matched against the
/// table's <see cref="KeyField"/>, each of <see cref="Fields"/> added as the attribute <c>{Table}.{Field}</c> (null when
/// no row matches).
/// </summary>
public sealed record TableJoin(string Table, string LocalField, string KeyField, IReadOnlyList<string> Fields);
