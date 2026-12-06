using System.Globalization;
using GeoAssets.Core.Models;
using Npgsql;
using NpgsqlTypes;

namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// The organizations a bounded read covers (XD01-497), as the SQL takes them: the caller's organization, the shared rows
/// (<see cref="Guid.Empty"/>) and every organization a <see cref="FeatureReadGrant"/> covers whole, in
/// <see cref="Organizations"/>; a grant narrowed to scopes as its (organization, scope) pairs, in
/// <see cref="ScopedOrganizations"/>/<see cref="Scopes"/> (parallel arrays) and <see cref="ScopedKeys"/>
/// (<c>{organization}|{scope}</c>, the organization in <c>D</c> form as PostgreSQL's <c>uuid::text</c> writes it).
/// </summary>
internal sealed class FeatureReadScope
{
    private const string StampSql = """
        SELECT set_config('app.read_grant_organizations', @organizations::text, true),
               set_config('app.read_grant_scopes', @scopes::text, true)
        """;

    private FeatureReadScope(Guid[] organizations, Guid[] scopedOrganizations, string[] scopes)
    {
        Organizations = organizations;
        ScopedOrganizations = scopedOrganizations;
        Scopes = scopes;
        ScopedKeys = [.. scopedOrganizations.Zip(scopes, Key)];
    }

    /// <summary>The organizations whose rows are read whole.</summary>
    public Guid[] Organizations { get; }

    /// <summary>The organization of each scoped pair (parallel to <see cref="Scopes"/>).</summary>
    public Guid[] ScopedOrganizations { get; }

    /// <summary>The scope of each scoped pair (parallel to <see cref="ScopedOrganizations"/>).</summary>
    public string[] Scopes { get; }

    /// <summary>Each scoped pair as <c>{organization}|{scope}</c>.</summary>
    public string[] ScopedKeys { get; }

    /// <summary>Whether a grant widens the read beyond the tenant's organization and the shared rows.</summary>
    public bool IsWidened { get; private init; }

    /// <summary>
    /// The scope of a caller of <paramref name="organizationId"/> (<see cref="Guid.Empty"/> = none: the shared rows) with
    /// <paramref name="grants"/>. A grant on the caller's own organization or on the shared rows adds nothing.
    /// </summary>
    public static FeatureReadScope Of(Guid organizationId, IReadOnlyList<FeatureReadGrant> grants)
    {
        ArgumentNullException.ThrowIfNull(grants);

        var organizations = new List<Guid> { organizationId };
        if (organizationId != Guid.Empty) organizations.Add(Guid.Empty);

        var scopedOrganizations = new List<Guid>();
        var scopes = new List<string>();
        foreach (var grant in grants)
        {
            if (organizations.Contains(grant.OrganizationId)) continue;
            if (grant.ScopeIds is null)
            {
                organizations.Add(grant.OrganizationId);
                continue;
            }

            foreach (var scope in grant.ScopeIds.Distinct(StringComparer.Ordinal))
            {
                scopedOrganizations.Add(grant.OrganizationId);
                scopes.Add(scope);
            }
        }

        var widened = organizations.Count > (organizationId == Guid.Empty ? 1 : 2) || scopes.Count > 0;
        return new FeatureReadScope([.. organizations], [.. scopedOrganizations], [.. scopes]) { IsWidened = widened };
    }

    /// <summary>
    /// For a widened scope, sets what it adds, transaction-local, for the row-level security policies (XD01-601):
    /// <c>app.read_grant_organizations</c> = <see cref="Organizations"/> and <c>app.read_grant_scopes</c> =
    /// <see cref="ScopedKeys"/> — what <c>geo_entity</c>'s and the tile rollup's read policies admit beyond the session's
    /// organization and the shared rows. Nothing for a scope that is not widened: the policies' defaults already cover it.
    /// Transaction-local, so a pooled connection never carries one request's grants into another.
    /// </summary>
    public async Task StampAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        if (!IsWidened) return;

        var command = new NpgsqlCommand(StampSql, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.Add(new NpgsqlParameter("organizations", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = Organizations });
            command.Parameters.Add(new NpgsqlParameter("scopes", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = ScopedKeys });
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static string Key(Guid organizationId, string scope) =>
        organizationId.ToString("D", CultureInfo.InvariantCulture) + "|" + scope;
}
