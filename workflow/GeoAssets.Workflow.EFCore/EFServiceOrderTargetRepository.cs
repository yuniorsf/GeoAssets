using System.Globalization;
using System.Text;
using GeoAssets.Core.Models;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence.Entities;
using GeoAssets.Workflow.Targets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace GeoAssets.Workflow.Persistence;

/// <summary>
/// EF Core implementation of <see cref="IServiceOrderTargetReader"/> and
/// <see cref="IServiceOrderTargetWriter"/> over the <c>ServiceOrderTargets</c> table (XD01-306).
/// The contract it honours is the member documentation on those two interfaces; what follows
/// is only how.
///
/// <para><b>Tenancy.</b> Every operation addressed to one order ignores the tenant query filter,
/// for the reason <see cref="EFServiceOrderRepository"/>'s single-record fetches do: the caller
/// has already authorized the order itself, possibly through a cross-organization grant, and a
/// tenant-equality filter would hide a granted order's targets. <see cref="FindOpenUsagesAsync"/>,
/// the one search across orders, looks only inside the organization that owns the excluded
/// order (the caller's own organization when that order does not exist yet). On PostgreSQL the
/// row-level-security policy on the table is the backstop for all of it.</para>
///
/// <para><b>Vertical.</b> Every member addresses in-process orders: the rows of
/// <see cref="TargetLedger.KernelVerticalId"/> (XD01-379). A remote vertical's rows — the global target ledger's,
/// written by <see cref="EFTargetLedgerStore"/> — are never read, changed or removed here, even when their order id
/// matches, except that <see cref="FindOpenUsagesAsync"/> reports them: exclusivity holds across verticals.</para>
///
/// <para><b>Writes bypass the change tracker</b> (one <c>INSERT … ON CONFLICT DO NOTHING</c>,
/// <c>ExecuteUpdate</c>, <c>ExecuteDelete</c>), so each is atomic in the database rather than a
/// read-then-save: two connections adding the same feature both succeed with one row stored —
/// with the same target id or different ones (XD01-567) —, and of two connections updating the
/// same version exactly one wins. The insert's <c>ON CONFLICT</c> clause is understood by
/// PostgreSQL and SQLite, the two engines this context runs on.</para>
/// </summary>
public sealed class EFServiceOrderTargetRepository : IServiceOrderTargetReader, IServiceOrderTargetWriter
{
    /// <summary>How many ids go into one <c>IN (…)</c> list before a lookup or delete is split.</summary>
    internal const int IdChunkSize = 1000;

    /// <summary>How many rows go into one insert statement (20 parameters each).</summary>
    internal const int InsertRowsPerStatement = 100;

    /// <summary>Every mapped column of <see cref="ServiceOrderTargetRecord"/>, with how to read its value.</summary>
    internal static readonly IReadOnlyList<(string Property, Func<ServiceOrderTargetRecord, object?> Value)> InsertColumns =
    [
        (nameof(ServiceOrderTargetRecord.Id), r => r.Id),
        (nameof(ServiceOrderTargetRecord.ServiceOrderId), r => r.ServiceOrderId),
        (nameof(ServiceOrderTargetRecord.VerticalId), r => r.VerticalId),
        (nameof(ServiceOrderTargetRecord.KernelOrderId), r => r.KernelOrderId),
        (nameof(ServiceOrderTargetRecord.OrderTypeId), r => r.OrderTypeId),
        (nameof(ServiceOrderTargetRecord.Exclusivity), r => r.Exclusivity),
        (nameof(ServiceOrderTargetRecord.FeatureId), r => r.FeatureId),
        (nameof(ServiceOrderTargetRecord.AssetTypeId), r => r.AssetTypeId),
        (nameof(ServiceOrderTargetRecord.Alias), r => r.Alias),
        (nameof(ServiceOrderTargetRecord.ActivityIdsJson), r => r.ActivityIdsJson),
        (nameof(ServiceOrderTargetRecord.Status), r => r.Status),
        (nameof(ServiceOrderTargetRecord.ConflictLevel), r => r.ConflictLevel),
        (nameof(ServiceOrderTargetRecord.Note), r => r.Note),
        (nameof(ServiceOrderTargetRecord.Longitude), r => r.Longitude),
        (nameof(ServiceOrderTargetRecord.Latitude), r => r.Latitude),
        (nameof(ServiceOrderTargetRecord.AddedAt), r => r.AddedAt),
        (nameof(ServiceOrderTargetRecord.AddedBy), r => r.AddedBy),
        (nameof(ServiceOrderTargetRecord.OrganizationId), r => r.OrganizationId),
        (nameof(ServiceOrderTargetRecord.Version), r => r.Version),
        (nameof(ServiceOrderTargetRecord.ReleasedAt), r => r.ReleasedAt),
    ];

    private readonly ServiceOrderDbContext _db;
    private readonly OrderTypeRegistry? _orderTypeRegistry;
    private readonly TimeProvider _timeProvider;

    /// <param name="db">The same scoped context the order repository uses.</param>
    /// <param name="orderTypeRegistry">
    /// Source of each holding order type's exclusivity and terminal states. Without it every
    /// usage reports <see cref="OrderTargetExclusivity.None"/> and the default order graph decides
    /// what is terminal.
    /// </param>
    /// <param name="timeProvider">Clock for the release stamp of targets added to an already-closed order.</param>
    public EFServiceOrderTargetRepository(
        ServiceOrderDbContext db,
        OrderTypeRegistry? orderTypeRegistry = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _orderTypeRegistry = orderTypeRegistry;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    // ── Read ──────────────────────────────────────────────────────────────────

    public async Task<PagedResult<ServiceOrderTarget>> GetPageAsync(OrderTargetQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();

        var matches = TargetsOf(query.OrderId);
        if (query.Status is { } status)
            matches = matches.Where(t => t.Status == status);
        if (query.ConflictLevel is { } conflictLevel)
        {
            var level = (int)conflictLevel;
            matches = matches.Where(t => t.ConflictLevel == level);
        }

        var totalCount = await matches.CountAsync(ct).ConfigureAwait(false);
        var skip = query.Skip;
        if (skip >= totalCount)
            return new PagedResult<ServiceOrderTarget> { Items = [], TotalCount = totalCount };

        var records = await Sort(matches, OrderTargetSortKeys.Resolve(query.SortBy), query.Descending)
            .Skip(skip)
            .Take(query.PageSize)
            .ToListAsync(ct).ConfigureAwait(false);

        return new PagedResult<ServiceOrderTarget>
        {
            Items = records.Select(ServiceOrderTargetMapper.ToDomain).ToList(),
            TotalCount = totalCount,
        };
    }

    public async Task<ServiceOrderTarget?> GetByIdAsync(string orderId, string targetId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        ct.ThrowIfCancellationRequested();

        var record = await TargetsOf(orderId)
            .FirstOrDefaultAsync(t => t.Id == targetId, ct).ConfigureAwait(false);

        return record is null ? null : ServiceOrderTargetMapper.ToDomain(record);
    }

    public Task<int> CountAsync(string orderId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);
        ct.ThrowIfCancellationRequested();

        return TargetsOf(orderId).CountAsync(ct);
    }

    public async Task<IReadOnlyList<OrderTargetUsage>> FindOpenUsagesAsync(
        IReadOnlyCollection<string> featureIds, string excludingOrderId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(featureIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(excludingOrderId);
        ct.ThrowIfCancellationRequested();

        var wanted = featureIds.Where(id => id is not null).Distinct(StringComparer.Ordinal).ToArray();
        if (wanted.Length == 0) return [];

        var owningOrganizationId = await _db.ServiceOrders.IgnoreQueryFilters()
            .Where(o => o.Id == excludingOrderId)
            .Select(o => (Guid?)o.OrganizationId)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

        // IgnoreQueryFilters() switches off the filter of every entity in the query, so the
        // branch that scopes by the excluded order's organization states that scope itself, and
        // the other branch keeps both tenant filters (targets and the joined orders).
        var candidates = owningOrganizationId is { } organizationId
            ? _db.ServiceOrderTargets.IgnoreQueryFilters().Where(t => t.OrganizationId == organizationId)
            : _db.ServiceOrderTargets;

        var usages = new List<OrderTargetUsage>();
        foreach (var chunk in wanted.Chunk(IdChunkSize))
        {
            usages.AddRange(await KernelUsagesAsync(candidates, chunk, excludingOrderId, ct).ConfigureAwait(false));
            usages.AddRange(await LedgerUsagesAsync(candidates, chunk, ct).ConfigureAwait(false));
        }

        return usages;
    }

    /// <summary>Open usages of in-process orders (the kernel's), joined with their orders, except <paramref name="excludingOrderId"/>'s.</summary>
    private async Task<IEnumerable<OrderTargetUsage>> KernelUsagesAsync(
        IQueryable<ServiceOrderTargetRecord> candidates, string[] chunk, string excludingOrderId, CancellationToken ct)
    {
        var kernel = TargetLedger.KernelVerticalId;
        var rows = await (
            from target in candidates.AsNoTracking()
            join order in _db.ServiceOrders on target.ServiceOrderId equals order.Id
            where chunk.Contains(target.FeatureId)
                && target.VerticalId == kernel
                && target.ReleasedAt == null
                && target.ServiceOrderId != excludingOrderId
            select new { target.FeatureId, order.Id, order.OrderTypeId, order.Status, order.ParentOrderId })
            .ToListAsync(ct).ConfigureAwait(false);

        return rows.Select(row => new OrderTargetUsage(
            row.FeatureId,
            row.Id,
            row.OrderTypeId,
            row.Status,
            row.ParentOrderId,
            _orderTypeRegistry?.Find(row.OrderTypeId)?.TargetPolicy?.Exclusivity ?? OrderTargetExclusivity.None));
    }

    /// <summary>
    /// Open usages of remote verticals' orders (XD01-379), which have no order row to join: their type and exclusivity
    /// are the ones stored with the target when it was reserved.
    /// </summary>
    private static async Task<IEnumerable<OrderTargetUsage>> LedgerUsagesAsync(
        IQueryable<ServiceOrderTargetRecord> candidates, string[] chunk, CancellationToken ct)
    {
        var kernel = TargetLedger.KernelVerticalId;
        var rows = await candidates.AsNoTracking()
            .Where(t => chunk.Contains(t.FeatureId) && t.VerticalId != kernel && t.ReleasedAt == null)
            .Select(t => new { t.FeatureId, t.ServiceOrderId, t.OrderTypeId, t.Exclusivity, t.VerticalId })
            .ToListAsync(ct).ConfigureAwait(false);

        return rows.Select(row => new OrderTargetUsage(
            row.FeatureId,
            row.ServiceOrderId,
            row.OrderTypeId ?? string.Empty,
            string.Empty,
            null,
            EFTargetLedgerStore.ToExclusivity(row.Exclusivity),
            row.VerticalId));
    }

    public async Task<OrderTargetExtent?> GetExtentAsync(string orderId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);
        ct.ThrowIfCancellationRequested();

        var box = await TargetsOf(orderId)
            .Where(t => t.Longitude != null && t.Latitude != null)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                MinLongitude = g.Min(t => t.Longitude),
                MinLatitude = g.Min(t => t.Latitude),
                MaxLongitude = g.Max(t => t.Longitude),
                MaxLatitude = g.Max(t => t.Latitude),
            })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

        return box is { MinLongitude: { } minLongitude, MinLatitude: { } minLatitude, MaxLongitude: { } maxLongitude, MaxLatitude: { } maxLatitude }
            ? new OrderTargetExtent(minLongitude, minLatitude, maxLongitude, maxLatitude)
            : null;
    }

    // ── Write ─────────────────────────────────────────────────────────────────

    public async Task<int> AddRangeAsync(string orderId, IReadOnlyCollection<ServiceOrderTarget> targets, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);
        ArgumentNullException.ThrowIfNull(targets);
        ct.ThrowIfCancellationRequested();

        if (targets.Count == 0) return 0;

        if (targets.Any(target => target is null
                || !string.Equals(target.OrderId, orderId, StringComparison.Ordinal)
                || !TargetLedger.IsKernel(target.VerticalId)))
            throw new ArgumentException($"Every target must belong to ServiceOrder '{orderId}'.", nameof(targets));

        var order = await _db.ServiceOrders.IgnoreQueryFilters()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.OrderTypeId, o.Status, o.OrganizationId })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"ServiceOrder '{orderId}' not found.");

        if (targets.Any(target => target.OrganizationId != order.OrganizationId))
            throw new ArgumentException($"Every target must carry the organization of ServiceOrder '{orderId}'.", nameof(targets));

        // A target joining an order that is already closed is born released: "released" means
        // the owning order reached a terminal state, whichever happened first.
        DateTime? releasedAt = ServiceOrderTransitions.IsTerminalState(_orderTypeRegistry?.Find(order.OrderTypeId), order.Status)
            ? _timeProvider.GetUtcNow().UtcDateTime
            : null;

        var seenFeatureIds = new HashSet<string>(StringComparer.Ordinal);
        var records = targets
            .Where(target => seenFeatureIds.Add(target.FeatureId))
            .Select(target => ServiceOrderTargetMapper.ToRecord(target, releasedAt))
            .ToList();

        return await InsertIfAbsentAsync(records, ct).ConfigureAwait(false);
    }

    public async Task UpdateAsync(ServiceOrderTarget target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ct.ThrowIfCancellationRequested();

        var targetId = target.Id;
        var orderId = target.OrderId;
        var expectedVersion = target.Version;
        var nextVersion = checked(expectedVersion + 1);
        var activityIdsJson = ServiceOrderTargetMapper.ToActivityIdsJson(target.ActivityIds);
        var status = target.Status;
        var conflictLevel = (int)target.ConflictLevel;
        var note = target.Note;

        // One compare-and-swap statement: it changes the row only while the row still carries
        // the version the caller read, so of two writers holding the same version one updates a
        // row and the other updates none — on any number of connections.
        var updated = await KernelTargets()
            .Where(t => t.Id == targetId && t.ServiceOrderId == orderId && t.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(t => t.ActivityIdsJson, activityIdsJson)
                    .SetProperty(t => t.Status, status)
                    .SetProperty(t => t.ConflictLevel, conflictLevel)
                    .SetProperty(t => t.Note, note)
                    .SetProperty(t => t.Version, nextVersion),
                ct).ConfigureAwait(false);

        if (updated > 0) return;

        var exists = await KernelTargets()
            .AnyAsync(t => t.Id == targetId && t.ServiceOrderId == orderId, ct).ConfigureAwait(false);

        if (!exists)
            throw new KeyNotFoundException($"ServiceOrderTarget '{targetId}' not found in ServiceOrder '{orderId}'.");

        throw new ServiceOrderConcurrencyException(orderId);
    }

    public async Task<int> RemoveAsync(string orderId, IReadOnlyCollection<string> targetIds, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);
        ArgumentNullException.ThrowIfNull(targetIds);
        ct.ThrowIfCancellationRequested();

        var ids = targetIds.Where(id => id is not null).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return 0;

        var removed = 0;
        foreach (var chunk in ids.Chunk(IdChunkSize))
        {
            removed += await KernelTargets()
                .Where(t => t.ServiceOrderId == orderId && chunk.Contains(t.Id))
                .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }

        return removed;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private IQueryable<ServiceOrderTargetRecord> TargetsOf(string orderId) =>
        KernelTargets().AsNoTracking().Where(t => t.ServiceOrderId == orderId);

    /// <summary>Every in-process order's target, unfiltered by tenant (see the class remarks).</summary>
    private IQueryable<ServiceOrderTargetRecord> KernelTargets()
    {
        var kernel = TargetLedger.KernelVerticalId;
        return _db.ServiceOrderTargets.IgnoreQueryFilters().Where(t => t.VerticalId == kernel);
    }

    /// <summary>
    /// The total order of the reader contract: the resolved key in the requested direction, then
    /// always the id ascending. Null aliases are forced after non-null ones when ascending and
    /// before them when descending, because PostgreSQL and SQLite disagree on where nulls go.
    /// </summary>
    private static IQueryable<ServiceOrderTargetRecord> Sort(IQueryable<ServiceOrderTargetRecord> targets, string sortKey, bool descending)
    {
        var sorted = (sortKey, descending) switch
        {
            (OrderTargetSortKeys.Alias, false) => targets.OrderBy(t => t.Alias == null).ThenBy(t => t.Alias),
            (OrderTargetSortKeys.Alias, true) => targets.OrderByDescending(t => t.Alias == null).ThenByDescending(t => t.Alias),
            (OrderTargetSortKeys.Status, false) => targets.OrderBy(t => t.Status),
            (OrderTargetSortKeys.Status, true) => targets.OrderByDescending(t => t.Status),
            (OrderTargetSortKeys.ConflictLevel, false) => targets.OrderBy(t => t.ConflictLevel),
            (OrderTargetSortKeys.ConflictLevel, true) => targets.OrderByDescending(t => t.ConflictLevel),
            (OrderTargetSortKeys.AddedAt, false) => targets.OrderBy(t => t.AddedAt),
            (OrderTargetSortKeys.AddedAt, true) => targets.OrderByDescending(t => t.AddedAt),
            (_, false) => targets.OrderBy(t => t.FeatureId),
            (_, true) => targets.OrderByDescending(t => t.FeatureId),
        };

        return sorted.ThenBy(t => t.Id);
    }

    /// <summary>
    /// Inserts <paramref name="records"/>, letting the database skip any whose
    /// (order, feature) pair is already stored, and returns how many rows were really written.
    /// </summary>
    private async Task<int> InsertIfAbsentAsync(List<ServiceOrderTargetRecord> records, CancellationToken ct)
    {
        var batches = records.Chunk(InsertRowsPerStatement).ToList();

        // The call is all-or-nothing — over several statements, and over a statement whose id
        // check (ThrowIfAnyIdIsTakenAsync) fails after it ran; a caller's own transaction already
        // guarantees that, so only open one when there is none.
        if (_db.Database.CurrentTransaction is not null)
            return await InsertBatchesAsync(batches, ct).ConfigureAwait(false);

        var transaction = await _db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var inserted = await InsertBatchesAsync(batches, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return inserted;
        }
    }

    /// <summary>
    /// One <c>INSERT … VALUES (…), (…) ON CONFLICT DO NOTHING</c> per batch, each followed — when it skipped a row — by
    /// <see cref="ThrowIfAnyIdIsTakenAsync"/>.
    /// </summary>
    private async Task<int> InsertBatchesAsync(List<ServiceOrderTargetRecord[]> batches, CancellationToken ct)
    {
        var inserted = 0;
        foreach (var batch in batches)
        {
            var (sql, parameters) = BuildInsertIfAbsent(_db, batch, returningAll: false);
            var written = await _db.Database.ExecuteSqlRawAsync(sql, parameters, ct).ConfigureAwait(false);
            if (written < batch.Length)
                await ThrowIfAnyIdIsTakenAsync(_db, batch, ct).ConfigureAwait(false);

            inserted += written;
        }

        return inserted;
    }

    /// <summary>
    /// The statement inserting <paramref name="batch"/> and skipping any row already stored, optionally followed by
    /// <c>RETURNING *</c> (<paramref name="returningAll"/>) — the inserted rows only, on PostgreSQL and SQLite alike.
    /// Table and column names come from the EF model and every value travels as a parameter typed by that column's own
    /// mapping, so the statement cannot drift from the schema.
    ///
    /// <para><b>Why the conflict clause names no target (XD01-567).</b> A row is "already stored" when its
    /// (vertical, order, feature) is — and, since every target id is derived from that triple
    /// (<see cref="TargetLedger.TargetId"/>; NeutralOperator.Server mirrors the ledger's ids unchanged), when its id is.
    /// PostgreSQL resolves a race only on the arbiter indexes of the <c>ON CONFLICT</c> clause: with
    /// <c>ON CONFLICT (vertical, order, feature)</c>, two connections inserting the very same row (same id) both passed
    /// that check and the loser failed on the primary key (23505 <c>PK_ServiceOrderTargets</c>). Without a target every
    /// unique key of the table — the primary key and the (vertical, order, feature) index, the only two in all three
    /// <c>ServiceOrderDbContext</c> chains — is an arbiter, so the loser skips its row. A row skipped for its id alone (a
    /// stored target of another feature, order or vertical holds that id) is not "already stored": the callers detect
    /// it with <see cref="ThrowIfAnyIdIsTakenAsync"/> and fail the call, as the primary key did before.</para>
    /// </summary>
    internal static (string Sql, List<object> Parameters) BuildInsertIfAbsent(
        ServiceOrderDbContext db, ServiceOrderTargetRecord[] batch, bool returningAll)
    {
        var entityType = db.Model.FindEntityType(typeof(ServiceOrderTargetRecord))
            ?? throw new InvalidOperationException($"{nameof(ServiceOrderTargetRecord)} is not part of the model.");
        var table = StoreObjectIdentifier.Table(entityType.GetTableName()!, entityType.GetSchema());
        var sql = db.GetService<ISqlGenerationHelper>();
        var columns = InsertColumns.Select(column => entityType.GetProperty(column.Property)).ToList();

        string Column(IProperty property) => sql.DelimitIdentifier(property.GetColumnName(table)!);

        var statement = new StringBuilder(
            $"INSERT INTO {sql.DelimitIdentifier(table.Name, table.Schema)} ({string.Join(", ", columns.Select(Column))}) VALUES ");

        // Only a factory for provider-typed parameters; it is never executed.
        using var parameterFactory = db.Database.GetDbConnection().CreateCommand();
        var parameters = new List<object>(batch.Length * columns.Count);
        for (var row = 0; row < batch.Length; row++)
        {
            statement.Append(row == 0 ? "(" : ", (");
            for (var column = 0; column < columns.Count; column++)
            {
                var name = sql.GenerateParameterName(string.Create(CultureInfo.InvariantCulture, $"t{row}_{column}"));
                var value = InsertColumns[column].Value(batch[row]);
                parameters.Add(columns[column].GetRelationalTypeMapping().CreateParameter(parameterFactory, name, value, columns[column].IsNullable));
                statement.Append(column == 0 ? string.Empty : ", ").Append(name);
            }

            statement.Append(')');
        }

        statement.Append(" ON CONFLICT DO NOTHING");
        if (returningAll)
            statement.Append(" RETURNING *");

        return (statement.ToString(), parameters);
    }

    /// <summary>
    /// Run after an insert of <paramref name="batch"/> (<see cref="BuildInsertIfAbsent"/>) that skipped a row: throws
    /// <see cref="DbUpdateException"/> when a stored target holds the id of a row of <paramref name="batch"/> for another
    /// (vertical, order, feature) — that row was skipped for its id alone, so it is not stored and must not count as
    /// held. The caller's transaction then undoes the rest of the call. A row skipped because its (vertical, order,
    /// feature) is stored — under the same id or another — passes, and so does one whose holder a concurrent delete
    /// already removed.
    ///
    /// <para>On PostgreSQL a holder that row-level security hides from the session (another organization's row, under a
    /// role that neither owns the tables nor bypasses row-level security) is found through
    /// <c>service_order_target_ids_taken</c> (XD01-609), a <c>SECURITY DEFINER</c> function of every
    /// <c>ServiceOrderDbContext</c> chain that answers only which of the given rows' ids another target holds — asked only
    /// for the ids no visible row holds, so a re-add of a row the session sees never calls it.</para>
    /// </summary>
    internal static async Task ThrowIfAnyIdIsTakenAsync(ServiceOrderDbContext db, ServiceOrderTargetRecord[] batch, CancellationToken ct)
    {
        var ids = batch.Select(r => r.Id).Distinct(StringComparer.Ordinal).ToArray();
        var holders = await db.ServiceOrderTargets.IgnoreQueryFilters().AsNoTracking()
            .Where(t => ids.Contains(t.Id))
            .Select(t => new { t.Id, t.VerticalId, t.ServiceOrderId, t.FeatureId })
            .ToListAsync(ct).ConfigureAwait(false);

        foreach (var holder in holders)
        {
            var refused = batch.FirstOrDefault(r => string.Equals(r.Id, holder.Id, StringComparison.Ordinal)
                && !(string.Equals(r.VerticalId, holder.VerticalId, StringComparison.Ordinal)
                    && string.Equals(r.ServiceOrderId, holder.ServiceOrderId, StringComparison.Ordinal)
                    && string.Equals(r.FeatureId, holder.FeatureId, StringComparison.Ordinal)));
            if (refused is not null)
                throw IdTaken(refused);
        }

        if (!IsPostgres(db)) return;

        var seen = holders.Select(h => h.Id).ToHashSet(StringComparer.Ordinal);
        var unseen = batch.Where(r => !seen.Contains(r.Id)).ToArray();
        if (unseen.Length == 0) return;

        var taken = await db.Database
            .SqlQueryRaw<int>(
                """SELECT taken.ordinal AS "Value" FROM service_order_target_ids_taken({0}, {1}, {2}, {3}) AS taken(ordinal)""",
                unseen.Select(r => r.Id).ToArray(),
                unseen.Select(r => r.VerticalId).ToArray(),
                unseen.Select(r => r.ServiceOrderId).ToArray(),
                unseen.Select(r => r.FeatureId).ToArray())
            .ToListAsync(ct).ConfigureAwait(false);
        if (taken.Count > 0)
            throw IdTaken(unseen[taken.Min() - 1]);
    }

    /// <summary>Whether <paramref name="db"/> runs on PostgreSQL (row-level security and the chains' functions), not SQLite.</summary>
    internal static bool IsPostgres(ServiceOrderDbContext db) =>
        string.Equals(db.Database.ProviderName, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal);

    private static DbUpdateException IdTaken(ServiceOrderTargetRecord refused) => new(
        $"ServiceOrderTarget id '{refused.Id}' is already used by another target, so the target of feature " +
        $"'{refused.FeatureId}' in order '{refused.ServiceOrderId}' cannot be stored.");
}
