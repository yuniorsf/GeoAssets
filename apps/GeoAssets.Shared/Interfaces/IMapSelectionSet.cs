namespace GeoAssets.Shared.Interfaces;

/// <summary>
/// The map's multi-feature selection (XD01-310): a bounded set of feature ids, compared ordinally.
/// Lives alongside <see cref="IFeatureSelectionState"/>, which stays the single "feature open in
/// the properties panel" state — the two are independent.
/// Every mutator ignores blank ids and duplicates, returns what it did, and raises
/// <see cref="Changed"/> exactly once when — and only when — that result is not
/// <see cref="MapSelectionChange.IsEmpty"/>.
/// <para>Each id keeps the source it was selected from (ADR-003 D3, XD01-522): the shared kernel or a distributor silo,
/// <see cref="MapSelectionEntry.SourceTenantDomain"/>. An id is held once, with the source it entered with; the overloads
/// taking plain ids select from the kernel. Sources are told apart ignoring case.</para>
/// </summary>
public interface IMapSelectionSet
{
    /// <summary>The selected feature ids.</summary>
    IReadOnlySet<string> Ids { get; }

    /// <summary>The most ids the selection holds; ids beyond it are reported as
    /// <see cref="MapSelectionChange.Overflow"/>, never dropped silently.</summary>
    int MaxCount { get; }

    /// <summary>Raised after the selection changed, or after ids were left out for capacity.</summary>
    event Action<MapSelectionChange>? Changed;

    /// <summary>Adds the ids not yet selected, in order, up to <see cref="MaxCount"/>.</summary>
    MapSelectionChange Add(IReadOnlyCollection<string> ids);

    /// <summary>Removes the ids that are selected.</summary>
    MapSelectionChange Remove(IReadOnlyCollection<string> ids);

    /// <summary>Removes <paramref name="id"/> when selected, otherwise adds it.</summary>
    MapSelectionChange Toggle(string id);

    /// <summary>Makes the selection exactly <paramref name="ids"/> (the first
    /// <see cref="MaxCount"/> distinct ones), reporting only the difference.</summary>
    MapSelectionChange Replace(IReadOnlyCollection<string> ids);

    /// <summary>Empties the selection.</summary>
    MapSelectionChange Clear();

    /// <summary>The source <paramref name="featureId"/> was selected from; <c>null</c> for the kernel or an id not selected.</summary>
    string? SourceOf(string featureId);

    /// <summary>The selected ids grouped by source: the kernel's first, then each silo's in ordinal order of its domain, ignoring case.</summary>
    IReadOnlyList<MapSelectionSourceIds> BySource();

    /// <summary>Like <see cref="Add(IReadOnlyCollection{string})"/>, each id with its source.</summary>
    MapSelectionChange Add(IReadOnlyCollection<MapSelectionEntry> entries);

    /// <summary>Like <see cref="Toggle(string)"/>; an id added takes <paramref name="entry"/>'s source.</summary>
    MapSelectionChange Toggle(MapSelectionEntry entry);

    /// <summary>Like <see cref="Replace(IReadOnlyCollection{string})"/>, each id with its source; an id kept takes its new
    /// source.</summary>
    MapSelectionChange Replace(IReadOnlyCollection<MapSelectionEntry> entries);
}
