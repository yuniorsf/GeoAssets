using System.Globalization;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Persistence.Postgres.Interceptors;
using GeoAssets.Provider.PostgreSQL.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// The PostGIS <see cref="IAttributeClassificationQuery"/> (XD01-502): one statement per classification over
/// <c>geo_entity.custom_attributes</c>, the asset type's rows found through its index and the attribute's presence through
/// the jsonb GIN index (<c>?</c>), so no feature leaves the database.
/// <list type="bullet">
///   <item><see cref="AttributeClassificationMethod.UniqueValues"/> (<see cref="UniqueValuesSql"/>): the non-blank values
///   grouped byte-wise (<c>COLLATE "C"</c>), counted, ordered by count descending then value, cut at the cap + 1 to tell a
///   truncation, with the total over every group.</item>
///   <item><see cref="AttributeClassificationMethod.EqualInterval"/> (<see cref="EqualIntervalSql"/>): the values cast to
///   <c>float8</c> only once a regular expression and a range check (magnitude zero or 1e-300–1e300) admit them — so a bad
///   value is counted, never a failed cast — their minimum and maximum, and each value's <c>width_bucket</c> counted.</item>
///   <item><see cref="AttributeClassificationMethod.Quantiles"/> (<see cref="QuantilesSql"/>): the same values,
///   <c>percentile_cont</c> at <c>i/N</c> for the inner breaks, and each value's class (<c>width_bucket</c> over the
///   breaks) counted.</item>
/// </list>
/// A numeric method meeting any value that is not a number throws <see cref="NonNumericAttributeException"/>.
/// <see cref="AttributeClassRanges"/> turns the breaks and counts into the ranges.
///
/// <para><b>Scope.</b> Like <see cref="PostgresVectorTileSource"/>: the read runs in a transaction stamped by
/// <see cref="TenantTransactionInterceptor"/> for the Row-Level Security policy, on a context built for the request's
/// <see cref="ITenantContext"/>, and the SQL keeps the caller's organization's rows and the shared
/// (<see cref="Guid.Empty"/>) ones — the shared ones alone without an organization — plus what the request's
/// <see cref="IFeatureReadGrants"/> adds (XD01-497), through <see cref="FeatureReadScope"/>.</para>
///
/// <para><b>Cancellation and bounds.</b> A request already cancelled throws <see cref="OperationCanceledException"/>
/// before touching the database. A started read is not handed the token (an abort mid-handshake can spoil a pooled
/// connection, see <see cref="PostgresAssetRenderQuery"/>); it runs under <c>statement_timeout</c> =
/// <see cref="QueryTimeout"/> (for its transaction only) and a client-side limit a little longer — past either,
/// <see cref="TimeoutException"/>.</para>
/// </summary>
public sealed class PostgresAttributeClassificationQuery : IAttributeClassificationQuery
{
    /// <summary>The longest a classification statement may run.</summary>
    public static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(60);

    /// <summary>How much longer than <see cref="QueryTimeout"/> the client waits, so the server's limit is the one met.</summary>
    private static readonly TimeSpan ClientGrace = TimeSpan.FromSeconds(5);

    /// <summary>The rows the caller sees, as <see cref="PostgresVectorTileSource"/> filters them (alias <c>e</c>).</summary>
    private const string ScopeFilter = """
        (e."OrganizationId" = ANY(@organizations) OR (e."OrganizationId" = ANY(@scopedOrganizations) AND EXISTS (
            SELECT 1 FROM geo_entity_attribute a
            JOIN unnest(@scopedOrganizations, @scopes) AS g(organization, scope) ON g.scope = a."Value"
            WHERE a."EntityId" = e."Id" AND a."Key" = 'scopeId' AND g.organization = e."OrganizationId")))
        """;

    internal const string UniqueValuesSql = $$"""
        WITH categories AS (
            SELECT (e.custom_attributes ->> @field) COLLATE "C" AS value, count(*) AS count
            FROM geo_entity e
            WHERE e."AssetTypeId" = @assetTypeId
              AND e.custom_attributes ? @field
              AND btrim(e.custom_attributes ->> @field, E' \t\n\r\f\x0B') <> ''
              AND {{ScopeFilter}}
            GROUP BY 1
        )
        SELECT (sum(c.count) OVER ())::bigint AS total, c.value, c.count
        FROM categories c
        ORDER BY c.count DESC, c.value
        LIMIT @limit
        """;

    /// <summary>
    /// The type's non-blank values of the field, <c>x</c> the number or <c>null</c> when it is not one (checked before
    /// any cast, in a <c>CASE</c>'s order).
    /// </summary>
    private const string NumericValuesSql = $$"""
        present AS MATERIALIZED (
            SELECT CASE
                       WHEN v.raw !~ '^-?[0-9]+(\.[0-9]+)?([eE][-+]?[0-9]{1,3})?$' THEN NULL
                       WHEN abs(v.raw::numeric) >= 1e300 OR (abs(v.raw::numeric) > 0 AND abs(v.raw::numeric) < 1e-300) THEN NULL
                       ELSE v.raw::float8
                   END AS x
            FROM (
                SELECT btrim(e.custom_attributes ->> @field, E' \t\n\r\f\x0B') AS raw
                FROM geo_entity e
                WHERE e."AssetTypeId" = @assetTypeId
                  AND e.custom_attributes ? @field
                  AND {{ScopeFilter}}
            ) AS v
            WHERE v.raw <> ''
        )
        """;

    internal const string EqualIntervalSql = $$"""
        WITH {{NumericValuesSql}},
        stats AS (
            SELECT count(*) AS total, count(*) - count(p.x) AS invalid, min(p.x) AS lo, max(p.x) AS hi
            FROM present p
        ),
        buckets AS (
            SELECT CASE WHEN s.hi = s.lo THEN 1 ELSE least(width_bucket(p.x, s.lo, s.hi, @classes), @classes) END AS bucket,
                   count(*) AS count
            FROM present p
            CROSS JOIN stats s
            WHERE p.x IS NOT NULL AND s.invalid = 0
            GROUP BY 1
        )
        SELECT s.total, s.invalid, s.lo, s.hi, NULL::float8[] AS breaks,
               (SELECT coalesce(array_agg(b.bucket ORDER BY b.bucket), '{}') FROM buckets b) AS buckets,
               (SELECT coalesce(array_agg(b.count ORDER BY b.bucket), '{}') FROM buckets b) AS counts
        FROM stats s
        """;

    internal const string QuantilesSql = $$"""
        WITH {{NumericValuesSql}},
        stats AS (
            SELECT count(*) AS total, count(*) - count(p.x) AS invalid, min(p.x) AS lo, max(p.x) AS hi,
                   percentile_cont(@fractions) WITHIN GROUP (ORDER BY p.x) AS breaks
            FROM present p
        ),
        buckets AS (
            SELECT width_bucket(p.x, s.breaks) + 1 AS bucket, count(*) AS count
            FROM present p
            CROSS JOIN stats s
            WHERE p.x IS NOT NULL AND s.invalid = 0
            GROUP BY 1
        )
        SELECT s.total, s.invalid, s.lo, s.hi, s.breaks,
               (SELECT coalesce(array_agg(b.bucket ORDER BY b.bucket), '{}') FROM buckets b) AS buckets,
               (SELECT coalesce(array_agg(b.count ORDER BY b.bucket), '{}') FROM buckets b) AS counts
        FROM stats s
        """;

    private readonly DbContextOptions<GeoAssetsDbContext> _dbOptions;
    private readonly ITenantContext _tenantContext;
    private readonly TimeProvider _timeProvider;
    private readonly IFeatureReadGrants? _readGrants;

    /// <param name="dbOptions">Options for the per-read contexts. Must not enable a retrying execution strategy: each read runs in an explicit transaction.</param>
    /// <param name="tenantContext">The request's tenant; <c>null</c> = none (the shared features only).</param>
    /// <param name="timeProvider">The client-side timeout's clock.</param>
    /// <param name="readGrants">What the request may read of other organizations (XD01-497); <c>null</c> = nothing.</param>
    public PostgresAttributeClassificationQuery(
        DbContextOptions<GeoAssetsDbContext> dbOptions,
        ITenantContext? tenantContext,
        TimeProvider timeProvider,
        IFeatureReadGrants? readGrants = null)
    {
        ArgumentNullException.ThrowIfNull(dbOptions);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _tenantContext = tenantContext ?? NullTenantContext.Instance;
        _dbOptions = new DbContextOptionsBuilder<GeoAssetsDbContext>(dbOptions)
            .AddInterceptors(new TenantTransactionInterceptor(_tenantContext))
            .Options;
        _timeProvider = timeProvider;
        _readGrants = readGrants;
    }

    public async Task<AttributeClassification> ClassifyAsync(string assetTypeId, AttributeClassificationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FindDefect(assetTypeId) is { } defect)
            throw new ArgumentException($"Invalid attribute classification request: {defect}.", nameof(request));
        ct.ThrowIfCancellationRequested();

        IReadOnlyList<FeatureReadGrant> grants = _readGrants is null ? [] : await _readGrants.GetAsync(ct).ConfigureAwait(false);
        var scope = FeatureReadScope.Of(_tenantContext.CurrentOrganizationId, grants);
        ct.ThrowIfCancellationRequested();

        return request.Method == AttributeClassificationMethod.UniqueValues
            ? await ClassifyUniqueValuesAsync(assetTypeId, request, scope).ConfigureAwait(false)
            : await ClassifyRangesAsync(assetTypeId, request, scope).ConfigureAwait(false);
    }

    private async Task<AttributeClassification> ClassifyUniqueValuesAsync(
        string assetTypeId, AttributeClassificationRequest request, FeatureReadScope scope)
    {
        var cap = request.EffectiveMaxCategories;
        var (total, categories) = await ReadAsync(
            scope,
            (connection, transaction) =>
            {
                var command = new NpgsqlCommand(UniqueValuesSql, connection, transaction);
                AddCommon(command.Parameters, assetTypeId, request.Field, scope);
                command.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = cap + 1 });
                return command;
            },
            async (reader, token) =>
            {
                long total = 0;
                var categories = new List<AttributeClass>();
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    total = reader.GetInt64(0);
                    categories.Add(AttributeClass.Category(reader.GetString(1), reader.GetInt64(2)));
                }

                return (total, categories);
            }).ConfigureAwait(false);

        var truncated = categories.Count > cap;
        return new AttributeClassification(
            assetTypeId, request.Field, request.Method, total, truncated, truncated ? categories[..cap] : categories);
    }

    private async Task<AttributeClassification> ClassifyRangesAsync(
        string assetTypeId, AttributeClassificationRequest request, FeatureReadScope scope)
    {
        var classes = request.EffectiveClasses;
        var quantiles = request.Method == AttributeClassificationMethod.Quantiles;
        var summary = await ReadAsync(
            scope,
            (connection, transaction) =>
            {
                var command = quantiles
                    ? new NpgsqlCommand(QuantilesSql, connection, transaction)
                    : new NpgsqlCommand(EqualIntervalSql, connection, transaction);
                AddCommon(command.Parameters, assetTypeId, request.Field, scope);
                command.Parameters.Add(quantiles
                    ? new NpgsqlParameter("fractions", NpgsqlDbType.Array | NpgsqlDbType.Double) { Value = Fractions(classes) }
                    : new NpgsqlParameter("classes", NpgsqlDbType.Integer) { Value = classes });
                return command;
            },
            ReadSummaryAsync).ConfigureAwait(false);

        if (summary.Invalid > 0)
            throw new NonNumericAttributeException(assetTypeId, request.Field, summary.Invalid, summary.Total);

        IReadOnlyList<AttributeClass> ranges = summary is { Total: > 0, Lo: { } lo, Hi: { } hi }
            ? quantiles
                ? AttributeClassRanges.Quantiles(lo, hi, summary.Breaks ?? [], summary.Buckets, summary.Counts)
                : AttributeClassRanges.EqualInterval(lo, hi, classes, summary.Buckets, summary.Counts)
            : [];
        return new AttributeClassification(assetTypeId, request.Field, request.Method, summary.Total, Truncated: false, ranges);
    }

    private static async Task<NumericSummary> ReadSummaryAsync(NpgsqlDataReader reader, CancellationToken token)
    {
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
            return new NumericSummary(0, 0, null, null, null, [], []);

        return new NumericSummary(
            reader.GetInt64(0),
            reader.GetInt64(1),
            await reader.IsDBNullAsync(2, token).ConfigureAwait(false) ? null : reader.GetDouble(2),
            await reader.IsDBNullAsync(3, token).ConfigureAwait(false) ? null : reader.GetDouble(3),
            await reader.IsDBNullAsync(4, token).ConfigureAwait(false) ? null : await reader.GetFieldValueAsync<double[]>(4, token).ConfigureAwait(false),
            await reader.GetFieldValueAsync<int[]>(5, token).ConfigureAwait(false),
            await reader.GetFieldValueAsync<long[]>(6, token).ConfigureAwait(false));
    }

    /// <summary>The inner quantile fractions of <paramref name="classes"/> classes: <c>1/N … (N−1)/N</c>.</summary>
    private static double[] Fractions(int classes) =>
        [.. Enumerable.Range(1, classes - 1).Select(i => (double)i / classes)];

    private static void AddCommon(NpgsqlParameterCollection parameters, string assetTypeId, string field, FeatureReadScope scope)
    {
        parameters.Add(new NpgsqlParameter("assetTypeId", NpgsqlDbType.Text) { Value = assetTypeId });
        parameters.Add(new NpgsqlParameter("field", NpgsqlDbType.Text) { Value = field });
        parameters.Add(new NpgsqlParameter("organizations", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = scope.Organizations });
        parameters.Add(new NpgsqlParameter("scopedOrganizations", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = scope.ScopedOrganizations });
        parameters.Add(new NpgsqlParameter("scopes", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = scope.Scopes });
    }

    /// <exception cref="TimeoutException">The statement ran past <see cref="QueryTimeout"/>.</exception>
    private async Task<T> ReadAsync<T>(
        FeatureReadScope scope, Func<NpgsqlConnection, NpgsqlTransaction, NpgsqlCommand> prepare, Func<NpgsqlDataReader, CancellationToken, Task<T>> read)
    {
        using var timeout = new CancellationTokenSource(QueryTimeout + ClientGrace, _timeProvider);
        try
        {
            return await ExecuteAsync(scope, prepare, read, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
        {
            throw Timeout(ex);
        }
        catch (PostgresException ex) when (string.Equals(ex.SqlState, PostgresErrorCodes.QueryCanceled, StringComparison.Ordinal))
        {
            throw Timeout(ex);
        }
        catch (NpgsqlException ex) when (ex.InnerException is TimeoutException)
        {
            throw Timeout(ex);
        }
    }

    private static TimeoutException Timeout(Exception inner) =>
        new(string.Create(CultureInfo.InvariantCulture, $"An attribute classification ran past its {QueryTimeout.TotalSeconds:0} s timeout."), inner);

    private async Task<T> ExecuteAsync<T>(
        FeatureReadScope scope,
        Func<NpgsqlConnection, NpgsqlTransaction, NpgsqlCommand> prepare,
        Func<NpgsqlDataReader, CancellationToken, Task<T>> read,
        CancellationToken timeout)
    {
        var db = new GeoAssetsDbContext(_dbOptions, _tenantContext);
        await using (db.ConfigureAwait(false))
        {
            // The transaction exists for the transaction-local stamps (TenantTransactionInterceptor's, the scope's grants) and
            // the local statement_timeout.
            var transaction = await db.Database.BeginTransactionAsync(timeout).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var connection = (NpgsqlConnection)db.Database.GetDbConnection();
                var npgsqlTransaction = (NpgsqlTransaction)transaction.GetDbTransaction();
                await LimitStatementTimeAsync(connection, npgsqlTransaction, timeout).ConfigureAwait(false);
                await scope.StampAsync(connection, npgsqlTransaction, timeout).ConfigureAwait(false);

                var command = prepare(connection, npgsqlTransaction);
                await using (command.ConfigureAwait(false))
                {
                    command.CommandTimeout = (int)(QueryTimeout + ClientGrace).TotalSeconds;
                    T result;
                    var reader = await command.ExecuteReaderAsync(timeout).ConfigureAwait(false);
                    await using (reader.ConfigureAwait(false))
                    {
                        result = await read(reader, timeout).ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(timeout).ConfigureAwait(false);
                    return result;
                }
            }
        }
    }

    private static async Task LimitStatementTimeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken timeout)
    {
        var limit = new NpgsqlCommand("SELECT set_config('statement_timeout', @timeout, true)", connection, transaction);
        await using (limit.ConfigureAwait(false))
        {
            limit.Parameters.Add(new NpgsqlParameter("timeout", NpgsqlDbType.Text)
            {
                Value = ((long)QueryTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture),
            });
            await limit.ExecuteScalarAsync(timeout).ConfigureAwait(false);
        }
    }

    private sealed record NumericSummary(
        long Total, long Invalid, double? Lo, double? Hi, double[]? Breaks, int[] Buckets, long[] Counts);
}
