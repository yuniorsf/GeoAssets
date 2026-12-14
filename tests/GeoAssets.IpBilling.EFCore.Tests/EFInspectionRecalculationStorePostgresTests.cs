using FluentAssertions;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Persistence;
using GeoAssets.Testing.Postgres;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GeoAssets.IpBilling.EFCore.Tests;

/// <summary>
/// XD01-320: <see cref="EFInspectionRecalculationStore"/> on the real provider (PostgreSQL, the migrated schema) — the
/// Distribuidora row lock <c>ExecuteLockedAsync</c> takes (<c>SELECT … FOR UPDATE</c>, PostgreSQL only) and the
/// corrections page's newest-first order, which SQLite cannot evaluate (no ORDER BY on a <see cref="DateTimeOffset"/>).
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class EFInspectionRecalculationStorePostgresTests : IAsyncLifetime, IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static readonly DateTimeOffset T0 = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    // SqlQueryRaw<int> maps a scalar result set through a column named "Value".
    private const string LockWaitersSql =
        """
        SELECT count(*)::int AS "Value"
        FROM pg_stat_activity
        WHERE datname = current_database()
          AND wait_event_type = 'Lock'
        """;

    private readonly TrackedDatabases _databases = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _databases.DisposeAsync();

    ValueTask IAsyncDisposable.DisposeAsync() => _databases.DisposeAsync();

    private sealed record Seeded(Distribuidora Enel, Distribuidora Cpfl, Municipio Santos, FaturamentoPosting Posting);

    private static async Task<Seeded> SeedAsync(IpBillingDbContext db)
    {
        var distribuidoras = new EFDistribuidoraRepository(db);
        var enel = new Distribuidora { OrganizationId = Guid.NewGuid(), Name = "Enel SP" };
        var cpfl = new Distribuidora { OrganizationId = Guid.NewGuid(), Name = "CPFL" };
        await distribuidoras.AddAsync(enel);
        await distribuidoras.AddAsync(cpfl);
        await distribuidoras.SaveChangesAsync();

        var municipios = new EFMunicipioRepository(db);
        var santos = new Municipio
        {
            IbgeCode = "3548500", Name = "Santos", Uf = "SP", DistribuidoraOrganizationId = enel.OrganizationId, DistribuidoraId = enel.Id,
        };
        await municipios.AddAsync(santos);
        await municipios.SaveChangesAsync();

        var faturamentos = new EFFaturamentoRepository(db);
        await faturamentos.PostOrderCalculationAsync(
            "fisc-1", santos.Id, "2026-03", 100m, FaturamentoPostingMode.Accumulate, T0, isProvisional: true);
        await faturamentos.SaveChangesAsync();
        var posting = (await faturamentos.GetPostingsByOrderAsync("fisc-1")).Single();

        return new Seeded(enel, cpfl, santos, posting);
    }

    private static FaturamentoPostingCorrection Correction(
        Guid distribuidoraId,
        FaturamentoPosting posting,
        DateTimeOffset appliedAt,
        string competencia = "2026-03",
        string serviceOrderId = "fisc-1",
        InspectionRecalculationOutcome outcome = InspectionRecalculationOutcome.Unchanged,
        decimal newKwh = 100m,
        decimal differenceKwh = 0m) => new()
    {
        RunId              = Guid.NewGuid(),
        DistribuidoraId    = distribuidoraId,
        PostingId          = posting.Id,
        ServiceOrderId     = serviceOrderId,
        MunicipioId        = posting.MunicipioId,
        Competencia        = competencia,
        Outcome            = outcome,
        WasProvisional     = true,
        OldKwh             = posting.DeltaOrBaselineKwh,
        NewKwh             = newKwh,
        DifferenceKwh      = differenceKwh,
        NewRetroactiveDays = 90,
        NewAnchorCompetencia = "2025-12",
        RequestedBy        = "user-1",
        AppliedAt          = appliedAt,
    };

    [Fact]
    public async Task ExecuteLockedAsync_SecondCallOnTheSameDistribuidora_WaitsForTheFirstToCommit()
    {
        var database = await IpBillingPostgres.NewMigratedDatabaseAsync(_databases);
        await using var seedDb = IpBillingPostgres.NewContext(database);
        await seedDb.Database.MigrateAsync();
        var seeded = await SeedAsync(seedDb);

        await using var dbA = IpBillingPostgres.NewContext(database);
        await using var dbB = IpBillingPostgres.NewContext(database);
        await using var observer = IpBillingPostgres.NewContext(database);
        var storeA = new EFInspectionRecalculationStore(dbA);
        var storeB = new EFInspectionRecalculationStore(dbB);
        var aHoldsTheLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = Task.Run(() => storeA.ExecuteLockedAsync(seeded.Enel.Id, async ct =>
        {
            await storeA.StageCorrectionAsync(
                Correction(seeded.Enel.Id, seeded.Posting, T0.AddDays(30), outcome: InspectionRecalculationOutcome.Applied, newKwh: 125m, differenceKwh: 25m),
                ct);
            aHoldsTheLock.SetResult();
            await releaseA.Task.WaitAsync(ct);
            return "a";
        }));
        Task<int> second;
        try
        {
            await aHoldsTheLock.Task.WaitAsync(Timeout);

            // B's work reads the corrections only once it holds the lock: under READ COMMITTED it then sees A's commit.
            second = Task.Run(() => storeB.ExecuteLockedAsync(seeded.Enel.Id, ct => dbB.FaturamentoPostingCorrections.CountAsync(ct)));

            await WaitForLockWaiterAsync(observer);
            second.IsCompleted.Should().BeFalse("B is blocked on the Distribuidora's row lock A holds");
        }
        finally
        {
            releaseA.TrySetResult();
        }

        (await first.WaitAsync(Timeout)).Should().Be("a");
        (await second.WaitAsync(Timeout)).Should().Be(1, "B ran after A committed its correction");
        var ledger = await new EFFaturamentoRepository(observer).GetByMunicipioAndCompetenciaAsync(seeded.Santos.Id, "2026-03");
        ledger!.KwhFaturado.Should().Be(125m);
    }

    [Fact]
    public async Task ExecuteLockedAsync_AnotherDistribuidora_IsNotBlockedByTheHeldLock()
    {
        var database = await IpBillingPostgres.NewMigratedDatabaseAsync(_databases);
        await using var seedDb = IpBillingPostgres.NewContext(database);
        await seedDb.Database.MigrateAsync();
        var seeded = await SeedAsync(seedDb);

        await using var dbA = IpBillingPostgres.NewContext(database);
        await using var dbC = IpBillingPostgres.NewContext(database);
        var storeA = new EFInspectionRecalculationStore(dbA);
        var storeC = new EFInspectionRecalculationStore(dbC);
        var aHoldsTheLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = Task.Run(() => storeA.ExecuteLockedAsync(seeded.Enel.Id, async ct =>
        {
            aHoldsTheLock.SetResult();
            await releaseA.Task.WaitAsync(ct);
            return 1;
        }));
        try
        {
            await aHoldsTheLock.Task.WaitAsync(Timeout);

            var other = await Task.Run(() => storeC.ExecuteLockedAsync(seeded.Cpfl.Id, _ => Task.FromResult(2))).WaitAsync(Timeout);

            other.Should().Be(2);
            first.IsCompleted.Should().BeFalse();
        }
        finally
        {
            releaseA.TrySetResult();
        }

        (await first.WaitAsync(Timeout)).Should().Be(1);
    }

    [Fact]
    public async Task ExecuteLockedAsync_WorkThrows_RollsBackAndReleasesTheLock()
    {
        var database = await IpBillingPostgres.NewMigratedDatabaseAsync(_databases);
        await using var seedDb = IpBillingPostgres.NewContext(database);
        await seedDb.Database.MigrateAsync();
        var seeded = await SeedAsync(seedDb);
        await using var db = IpBillingPostgres.NewContext(database);
        var store = new EFInspectionRecalculationStore(db);

        var act = () => store.ExecuteLockedAsync<int>(seeded.Enel.Id, async ct =>
        {
            await store.StageCorrectionAsync(Correction(seeded.Enel.Id, seeded.Posting, T0), ct);
            await db.SaveChangesAsync(ct);
            throw new InvalidOperationException("boom");
        });

        await act.Should().ThrowAsync<InvalidOperationException>();
        await using var verify = IpBillingPostgres.NewContext(database);
        (await verify.FaturamentoPostingCorrections.CountAsync()).Should().Be(0);
        var again = await new EFInspectionRecalculationStore(verify)
            .ExecuteLockedAsync(seeded.Enel.Id, _ => Task.FromResult(7)).WaitAsync(Timeout);
        again.Should().Be(7, "the failed run's transaction ended, so its row lock is gone");
    }

    [Fact]
    public async Task GetCorrectionsPageAsync_PagesTheDistribuidorasRowsNewestFirst_WithTheFullTotal()
    {
        await using var db = await IpBillingPostgres.NewContextOnMigratedDatabaseAsync(_databases);
        await db.Database.MigrateAsync();
        var seeded = await SeedAsync(db);
        var store = new EFInspectionRecalculationStore(db);
        var oldest = Correction(seeded.Enel.Id, seeded.Posting, T0);
        var newest = Correction(seeded.Enel.Id, seeded.Posting, T0.AddHours(2));
        var tiedLaterCompetencia = Correction(seeded.Enel.Id, seeded.Posting, T0.AddHours(1), competencia: "2026-03", serviceOrderId: "fisc-b");
        var tiedEarlierCompetencia = Correction(seeded.Enel.Id, seeded.Posting, T0.AddHours(1), competencia: "2026-02", serviceOrderId: "fisc-z");
        var tiedSameCompetencia = Correction(seeded.Enel.Id, seeded.Posting, T0.AddHours(1), competencia: "2026-03", serviceOrderId: "fisc-a");
        var otherDistribuidora = Correction(seeded.Cpfl.Id, seeded.Posting, T0.AddHours(5));
        foreach (var correction in new[] { oldest, tiedLaterCompetencia, otherDistribuidora, newest, tiedEarlierCompetencia, tiedSameCompetencia })
        {
            await store.StageCorrectionAsync(correction);
        }

        await db.SaveChangesAsync();

        await using var reader = IpBillingPostgres.NewContext(db.Database.GetConnectionString()!);
        var readerStore = new EFInspectionRecalculationStore(reader);
        var first = await readerStore.GetCorrectionsPageAsync(seeded.Enel.Id, 1, 2);
        var second = await readerStore.GetCorrectionsPageAsync(seeded.Enel.Id, 2, 2);
        var third = await readerStore.GetCorrectionsPageAsync(seeded.Enel.Id, 3, 2);
        var beyond = await readerStore.GetCorrectionsPageAsync(seeded.Enel.Id, 4, 2);

        first.Items.Concat(second.Items).Concat(third.Items).Select(c => c.Id).Should().Equal(
            newest.Id, tiedEarlierCompetencia.Id, tiedSameCompetencia.Id, tiedLaterCompetencia.Id, oldest.Id);
        first.Items.Should().HaveCount(2);
        beyond.Items.Should().BeEmpty();
        new[] { first, second, third, beyond }.Should().OnlyContain(p => p.TotalCount == 5);
        first.Items[0].Should().BeEquivalentTo(newest, "every field round-trips through the timestamptz/numeric columns");
        (await readerStore.GetCorrectionsPageAsync(seeded.Cpfl.Id, 1, 10)).Items.Select(c => c.Id).Should().Equal(otherDistribuidora.Id);
    }

    private static async Task WaitForLockWaiterAsync(IpBillingDbContext observer)
    {
        using var deadline = new CancellationTokenSource(Timeout);
        while (await observer.Database.SqlQueryRaw<int>(LockWaitersSql).SingleAsync(deadline.Token) == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(25), deadline.Token);
        }
    }
}
