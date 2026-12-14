using GeoAssets.NeutralOperator.Application.Organizations;

namespace GeoAssets.Workflow.Tests.Isp.NeutralOperator;

/// <summary>
/// An <see cref="IOrganizationNameReader"/> that knows <paramref name="names"/> and records every lookup — the ids it was
/// asked for and the token it was handed — so a test proves a read resolves its organizations in one batch (XD01-683).
/// Answers as the port promises: unknown ids and <see cref="Guid.Empty"/> are absent.
/// </summary>
internal sealed class CountingOrganizationNameReader(IReadOnlyDictionary<Guid, string> names) : IOrganizationNameReader
{
    private readonly List<IReadOnlyCollection<Guid>> _calls = [];
    private readonly List<CancellationToken> _tokens = [];

    /// <summary>The ids of each lookup, in call order.</summary>
    public IReadOnlyList<IReadOnlyCollection<Guid>> Calls => _calls;

    /// <summary>The token of each lookup, in call order.</summary>
    public IReadOnlyList<CancellationToken> Tokens => _tokens;

    public Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(organizationIds);
        _calls.Add([.. organizationIds]);
        _tokens.Add(ct);

        IReadOnlyDictionary<Guid, string> known = organizationIds
            .Where(id => id != Guid.Empty && names.ContainsKey(id))
            .Distinct()
            .ToDictionary(id => id, id => names[id]);
        return Task.FromResult(known);
    }
}
