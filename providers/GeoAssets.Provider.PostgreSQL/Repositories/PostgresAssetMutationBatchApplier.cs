using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Providers;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;
using GeoAssets.Persistence.Postgres.Interceptors;
using GeoAssets.Provider.PostgreSQL.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// PostgreSQL implementation of <see cref="IAssetMutationBatchApplier"/> (XD01-337): applies a
/// batch through the provider's existing write path — <see cref="IdempotentMutationBatchApplier"/>
/// over <see cref="ValidatingAssetProvider"/> over <see cref="PostgresAssetProvider"/>, recording
/// the batch in <see cref="EFAppliedMutationBatchStore"/> — all on one short-lived
/// <see cref="GeoAssetsDbContext"/> and inside one transaction.
///
/// <para><b>Tenant.</b> The context is built for the batch's organization, which scopes the write
/// the same three ways <see cref="PostgresAssetSpatialQuery"/> scopes a read: the context's query
/// filter (a feature of another organization is not found, so its mutation fails), the
/// transaction stamped by <see cref="TenantTransactionInterceptor"/> for the
/// <c>geo_entity</c>/<c>geo_entity_attribute</c>/<c>applied_mutation_batches</c> Row-Level
/// Security policies, and the batch record carrying that organization. A batch without an
/// organization is refused: there is no tenant to write it under. The per-batch provider is built for that
/// organization too, so it stamps it on every feature it writes: an upsert that creates a feature stores it as the
/// organization's, never as an organization-less (shared) row, and the batch's later items find it (XD01-453).</para>
///
/// <para><b>Once per batch.</b> The idempotency check, every mutation and the batch record commit
/// together. A redelivered batch finds its record and changes nothing; two deliveries racing each
/// other cannot both commit, because the second record collides with the first on its key and
/// rolls its transaction back — its retry then finds the record.</para>
///
/// <para><b>Cost.</b> <see cref="PostgresAssetProvider"/> reads the organization's features into
/// its cache on first use, so each batch reads that organization's catalog once. The Server
/// host's singleton provider is not used: it is built without a tenant and only ever sees
/// organization-less rows.</para>
///
/// <para><b>Dirty tiles (XD01-432).</b> With an <see cref="ITileInvalidation"/>, the regions the
/// batch's writes changed are handed to it once, after the transaction commits — never for a batch
/// that rolls back or that was already applied (it writes nothing) — and its failure never fails the
/// batch.</para>
/// </summary>
public sealed class PostgresAssetMutationBatchApplier : IAssetMutationBatchApplier
{
    private readonly DbContextOptions<GeoAssetsDbContext> _dbOptions;
    private readonly ILoggerFactory _loggerFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ITileInvalidation? _tileInvalidation;

    /// <param name="dbOptions">
    /// Options for the per-batch contexts. Must not enable a retrying execution strategy: each
    /// batch runs in an explicit transaction.
    /// </param>
    /// <param name="loggerFactory">Creates the per-batch <see cref="PostgresAssetProvider"/>'s logger.</param>
    /// <param name="timeProvider">Stamps the features' update time and the batch record.</param>
    /// <param name="tileInvalidation">Where a committed batch reports its dirty tiles; <c>null</c> = nowhere.</param>
    public PostgresAssetMutationBatchApplier(
        DbContextOptions<GeoAssetsDbContext> dbOptions,
        ILoggerFactory loggerFactory,
        TimeProvider timeProvider,
        ITileInvalidation? tileInvalidation = null)
    {
        ArgumentNullException.ThrowIfNull(dbOptions);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _dbOptions = dbOptions;
        _loggerFactory = loggerFactory;
        _timeProvider = timeProvider;
        _tileInvalidation = tileInvalidation;
    }

    public Task<AssetBatchAppliedEvent> ApplyAsync(AssetMutationBatchRequestedEvent batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.OrganizationId == Guid.Empty)
            throw new ArgumentException($"Asset mutation batch '{batch.BatchId}' names no organization to apply it under.", nameof(batch));
        return ApplyInScopeAsync(batch, ct);
    }

    /// <summary>
    /// Applies <paramref name="batch"/> to the shared catalog (XD01-507) — the features no organization owns — in one
    /// transaction with its idempotency record, exactly as <see cref="ApplyAsync"/> does for an organization: whatever
    /// organization the batch names, it is applied with no tenant (<see cref="Guid.Empty"/>), its new features stamped
    /// shared. Only a caller that has decided the batch is the shared catalog's calls this; the saga's entry,
    /// <see cref="ApplyAsync"/>, still refuses a batch naming no organization.
    /// </summary>
    public Task<AssetBatchAppliedEvent> ApplySharedAsync(AssetMutationBatchRequestedEvent batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        return ApplyInScopeAsync(batch with { OrganizationId = Guid.Empty }, ct);
    }

    private async Task<AssetBatchAppliedEvent> ApplyInScopeAsync(AssetMutationBatchRequestedEvent batch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var tenant = new BatchOrganization(batch.OrganizationId);
        var options = new DbContextOptionsBuilder<GeoAssetsDbContext>(_dbOptions)
            .AddInterceptors(new TenantTransactionInterceptor(tenant))
            .Options;

        // The provider, its validating decorator and the batch store all share — and on disposal
        // dispose — the one context, so the batch and its record go through one transaction.
        var db = new GeoAssetsDbContext(options, tenant);
        // The batch's organization, so a feature an upsert creates is stamped with it (XD01-453); the shared catalog's batch
        // (XD01-507) gets the organization-less provider, whose context's rows are the shared ones and whose new features
        // stay shared.
        var logger = _loggerFactory.CreateLogger<PostgresAssetProvider>();
        var postgres = batch.OrganizationId == Guid.Empty
            ? new PostgresAssetProvider(db, options, logger, _timeProvider, _tileInvalidation)
            : new PostgresAssetProvider(db, options, tenant, logger, _timeProvider, _tileInvalidation);
        // Reads by id through the batch's own transaction, never a load of the organization's whole catalog (XD01-449).
        postgres.ServeFromStoreThroughWriteContext();
        var catalog = new ValidatingAssetProvider(postgres);
        var store = new EFAppliedMutationBatchStore(db);
        await using (db.ConfigureAwait(false))
        await using (postgres.ConfigureAwait(false))
        await using (catalog.ConfigureAwait(false))
        await using (store.ConfigureAwait(false))
        {
            var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var applied = await new IdempotentMutationBatchApplier(catalog, store, _timeProvider)
                    .ApplyAsync(batch, ct)
                    .ConfigureAwait(false);

                await transaction.CommitAsync(ct).ConfigureAwait(false);
                await postgres.PublishDeferredDirtyTilesAsync(AfterCommitTileInvalidation.MutationBatchWriter).ConfigureAwait(false);
                return applied;
            }
        }
    }

    private sealed class BatchOrganization(Guid organizationId) : ITenantContext
    {
        public Guid CurrentOrganizationId { get; } = organizationId;
    }
}
