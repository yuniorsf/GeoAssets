using FluentAssertions;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Persistence;
using GeoAssets.IpBilling.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GeoAssets.IpBilling.EFCore.Tests;

/// <summary>
/// EF tests for <see cref="EFInspectionRecalculationStore"/> (XD01-320) over SQLite: reads, staging a correction,
/// the locked unit of work's commit/rollback and the retroactive-window writer. The row lock itself and the
/// corrections page's time ordering (SQLite cannot ORDER BY a <see cref="DateTimeOffset"/>) are proven on PostgreSQL
/// by <see cref="EFInspectionRecalculationStorePostgresTests"/>.
/// </summary>
public class EFInspectionRecalculationStoreTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private static async Task<Distribuidora> SeedDistribuidoraAsync(SqliteFixture fixture, string name = "Enel SP")
    {
        var repo = new EFDistribuidoraRepository(fixture.Context);
        var distribuidora = new Distribuidora { OrganizationId = Guid.NewGuid(), Name = name };
        await repo.AddAsync(distribuidora);
        await repo.SaveChangesAsync();
        return distribuidora;
    }

    private static async Task<Municipio> SeedMunicipioAsync(
        SqliteFixture fixture, string ibge, string name, Guid? distribuidoraId)
    {
        var repo = new EFMunicipioRepository(fixture.Context);
        var municipio = new Municipio
        {
            IbgeCode                    = ibge,
            Name                        = name,
            Uf                          = "SP",
            DistribuidoraOrganizationId = Guid.NewGuid(),
            DistribuidoraId             = distribuidoraId,
        };
        await repo.AddAsync(municipio);
        await repo.SaveChangesAsync();
        return municipio;
    }

    private static async Task<FaturamentoPosting> SeedPostingAsync(
        SqliteFixture fixture,
        string orderId,
        Guid municipioId,
        string competencia,
        decimal kwh,
        DateTimeOffset postedAt,
        FaturamentoPostingMode mode = FaturamentoPostingMode.Accumulate,
        bool isProvisional = true)
    {
        var repo = new EFFaturamentoRepository(fixture.Context);
        await repo.PostOrderCalculationAsync(orderId, municipioId, competencia, kwh, mode, postedAt, isProvisional);
        await repo.SaveChangesAsync();
        return (await new EFFaturamentoRepository(fixture.NewContext()).GetPostingsByOrderAsync(orderId))
            .Single(p => string.Equals(p.Competencia, competencia, StringComparison.Ordinal));
    }

    private static FaturamentoPostingCorrection Correction(
        Guid distribuidoraId,
        FaturamentoPosting posting,
        InspectionRecalculationOutcome outcome,
        decimal newKwh,
        decimal differenceKwh,
        DateTimeOffset appliedAt,
        int newDays = 90,
        string? newAnchor = "2025-12") => new()
    {
        RunId                 = Guid.NewGuid(),
        DistribuidoraId       = distribuidoraId,
        PostingId             = posting.Id,
        ServiceOrderId        = posting.ServiceOrderId,
        MunicipioId           = posting.MunicipioId,
        Competencia           = posting.Competencia,
        Outcome               = outcome,
        WasProvisional        = posting.IsProvisional,
        OldKwh                = posting.DeltaOrBaselineKwh,
        NewKwh                = newKwh,
        DifferenceKwh         = differenceKwh,
        OldRetroactiveDays    = posting.RetroactiveDays,
        OldAnchorCompetencia  = posting.RetroactiveAnchorCompetencia,
        NewRetroactiveDays    = newDays,
        NewAnchorCompetencia  = newAnchor,
        StandardWattsPerPoint = 130.5m,
        RequestedBy           = "user-1",
        AppliedAt             = appliedAt,
    };

    private static async Task<List<FaturamentoPostingCorrection>> AllCorrectionsAsync(SqliteFixture fixture)
    {
        var records = await fixture.NewContext().FaturamentoPostingCorrections.AsNoTracking().ToListAsync();
        return records.Select(IpBillingMapper.ToDomain).ToList();
    }

    // ── GetMunicipiosAsync ───────────────────────────────────────────────────

    [Fact]
    public async Task GetMunicipiosAsync_ReturnsOnlyTheDistribuidorasMunicipios_InNameOrder()
    {
        using var fixture = new SqliteFixture();
        var enel = await SeedDistribuidoraAsync(fixture, "Enel SP");
        var cpfl = await SeedDistribuidoraAsync(fixture, "CPFL");
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", enel.Id);
        var campinas = await SeedMunicipioAsync(fixture, "3509502", "Campinas", enel.Id);
        await SeedMunicipioAsync(fixture, "3543402", "Ribeirão Preto", cpfl.Id);
        await SeedMunicipioAsync(fixture, "3550308", "São Paulo", distribuidoraId: null);

        var municipios = await new EFInspectionRecalculationStore(fixture.NewContext()).GetMunicipiosAsync(enel.Id);

        municipios.Select(m => m.Id).Should().Equal(campinas.Id, santos.Id);
        municipios.Should().OnlyContain(m => m.DistribuidoraId == enel.Id);
    }

    [Fact]
    public async Task GetMunicipiosAsync_UnknownDistribuidora_ReturnsEmpty()
    {
        using var fixture = new SqliteFixture();
        var enel = await SeedDistribuidoraAsync(fixture);
        await SeedMunicipioAsync(fixture, "3548500", "Santos", enel.Id);

        (await new EFInspectionRecalculationStore(fixture.NewContext()).GetMunicipiosAsync(Guid.NewGuid()))
            .Should().BeEmpty();
    }

    // ── GetPostingsAsync ─────────────────────────────────────────────────────

    [Fact]
    public async Task GetPostingsAsync_ReturnsEveryModeOfTheRequestedMunicipiosOnly_OldestFirst()
    {
        using var fixture = new SqliteFixture();
        var enel = await SeedDistribuidoraAsync(fixture);
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", enel.Id);
        var campinas = await SeedMunicipioAsync(fixture, "3509502", "Campinas", enel.Id);
        var other = await SeedMunicipioAsync(fixture, "3543402", "Ribeirão Preto", distribuidoraId: null);
        await SeedPostingAsync(fixture, "fisc-late", santos.Id, "2026-03", 10m, T0.AddDays(2));
        await SeedPostingAsync(fixture, "lev-early", campinas.Id, "2026-02", 1000m, T0, FaturamentoPostingMode.Set, isProvisional: false);
        await SeedPostingAsync(fixture, "fisc-middle", campinas.Id, "2026-03", 20m, T0.AddDays(1));
        await SeedPostingAsync(fixture, "fisc-other", other.Id, "2026-03", 30m, T0.AddHours(1));

        var postings = await new EFInspectionRecalculationStore(fixture.NewContext())
            .GetPostingsAsync([santos.Id, campinas.Id], limit: 10);

        postings.Select(p => p.ServiceOrderId).Should().Equal("lev-early", "fisc-middle", "fisc-late");
        postings[0].Mode.Should().Be(FaturamentoPostingMode.Set);
    }

    [Fact]
    public async Task GetPostingsAsync_ReturnsAtMostTheLimit()
    {
        using var fixture = new SqliteFixture();
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", distribuidoraId: null);
        for (var i = 0; i < 4; i++)
        {
            await SeedPostingAsync(fixture, $"fisc-{i}", santos.Id, $"2026-0{i + 1}", 10m, T0.AddDays(i));
        }

        var postings = await new EFInspectionRecalculationStore(fixture.NewContext()).GetPostingsAsync([santos.Id], limit: 3);

        postings.Should().HaveCount(3);
        postings.Select(p => p.PostedAt).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task GetPostingsAsync_NoMunicipios_ReturnsEmpty()
    {
        using var fixture = new SqliteFixture();
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", distribuidoraId: null);
        await SeedPostingAsync(fixture, "fisc-1", santos.Id, "2026-03", 10m, T0);

        (await new EFInspectionRecalculationStore(fixture.NewContext()).GetPostingsAsync([], limit: 10)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task GetPostingsAsync_LimitBelowOne_Throws(int limit)
    {
        using var fixture = new SqliteFixture();
        var store = new EFInspectionRecalculationStore(fixture.Context);

        await store.Invoking(s => s.GetPostingsAsync([Guid.NewGuid()], limit)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await store.Invoking(s => s.GetPostingsAsync(null!, 10)).Should().ThrowAsync<ArgumentNullException>();
    }

    // ── StageCorrectionAsync ─────────────────────────────────────────────────

    [Fact]
    public async Task StageCorrectionAsync_Applied_UpdatesThePostingAndAddsTheDifferenceToTheLedger()
    {
        using var fixture = new SqliteFixture();
        var enel = await SeedDistribuidoraAsync(fixture);
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", enel.Id);
        var posting = await SeedPostingAsync(fixture, "fisc-1", santos.Id, "2026-03", 100.25m, T0);
        await SeedPostingAsync(fixture, "fisc-2", santos.Id, "2026-03", 50m, T0.AddHours(1));
        var correction = Correction(enel.Id, posting, InspectionRecalculationOutcome.Applied, 130.5m, 30.25m, T0.AddDays(30));

        var db = fixture.NewContext();
        await new EFInspectionRecalculationStore(db).StageCorrectionAsync(correction);
        await db.SaveChangesAsync();

        var fresh = new EFFaturamentoRepository(fixture.NewContext());
        var updated = (await fresh.GetPostingsByOrderAsync("fisc-1")).Single();
        updated.DeltaOrBaselineKwh.Should().Be(130.5m);
        updated.IsProvisional.Should().BeFalse();
        updated.RetroactiveDays.Should().Be(90);
        updated.RetroactiveAnchorCompetencia.Should().Be("2025-12");
        (await fresh.GetByMunicipioAndCompetenciaAsync(santos.Id, "2026-03"))!.KwhFaturado.Should().Be(180.5m);
        (await fresh.GetPostingsByOrderAsync("fisc-2")).Single().DeltaOrBaselineKwh.Should().Be(50m, "only the corrected posting changes");
        (await AllCorrectionsAsync(fixture)).Should().ContainSingle().Which.Should().BeEquivalentTo(correction);
    }

    [Fact]
    public async Task StageCorrectionAsync_Applied_NegativeDifference_LowersTheLedger()
    {
        using var fixture = new SqliteFixture();
        var enel = await SeedDistribuidoraAsync(fixture);
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", enel.Id);
        var posting = await SeedPostingAsync(fixture, "fisc-1", santos.Id, "2026-03", 100m, T0);

        var db = fixture.NewContext();
        await new EFInspectionRecalculationStore(db).StageCorrectionAsync(
            Correction(enel.Id, posting, InspectionRecalculationOutcome.Applied, 60.1234m, -39.8766m, T0.AddDays(30), newDays: 0, newAnchor: null));
        await db.SaveChangesAsync();

        var fresh = new EFFaturamentoRepository(fixture.NewContext());
        (await fresh.GetByMunicipioAndCompetenciaAsync(santos.Id, "2026-03"))!.KwhFaturado.Should().Be(60.1234m);
        var updated = (await fresh.GetPostingsByOrderAsync("fisc-1")).Single();
        updated.DeltaOrBaselineKwh.Should().Be(60.1234m);
        updated.RetroactiveDays.Should().Be(0);
        updated.RetroactiveAnchorCompetencia.Should().BeNull();
    }

    [Theory]
    [InlineData(InspectionRecalculationOutcome.Superseded)]
    [InlineData(InspectionRecalculationOutcome.Unchanged)]
    public async Task StageCorrectionAsync_NotApplied_LeavesKwhAndLedger_ButClearsTheFlagStoresTheWindowAndInsertsTheRow(
        InspectionRecalculationOutcome outcome)
    {
        using var fixture = new SqliteFixture();
        var enel = await SeedDistribuidoraAsync(fixture);
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", enel.Id);
        var posting = await SeedPostingAsync(fixture, "fisc-1", santos.Id, "2026-03", 100m, T0);
        var correction = Correction(enel.Id, posting, outcome, 130m, 0m, T0.AddDays(30), newDays: 45, newAnchor: "2026-01");
        if (outcome == InspectionRecalculationOutcome.Superseded)
        {
            correction.SupersededByPostingId = Guid.NewGuid();
        }

        var db = fixture.NewContext();
        await new EFInspectionRecalculationStore(db).StageCorrectionAsync(correction);
        await db.SaveChangesAsync();

        var fresh = new EFFaturamentoRepository(fixture.NewContext());
        var updated = (await fresh.GetPostingsByOrderAsync("fisc-1")).Single();
        updated.DeltaOrBaselineKwh.Should().Be(100m);
        updated.IsProvisional.Should().BeFalse();
        updated.RetroactiveDays.Should().Be(45);
        updated.RetroactiveAnchorCompetencia.Should().Be("2026-01");
        (await fresh.GetByMunicipioAndCompetenciaAsync(santos.Id, "2026-03"))!.KwhFaturado.Should().Be(100m);
        var stored = (await AllCorrectionsAsync(fixture)).Should().ContainSingle().Which;
        stored.Outcome.Should().Be(outcome);
        stored.Should().BeEquivalentTo(correction);
    }

    [Fact]
    public async Task StageCorrectionAsync_UnknownPosting_Throws_AndStagesNothing()
    {
        using var fixture = new SqliteFixture();
        var enel = await SeedDistribuidoraAsync(fixture);
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", enel.Id);
        var posting = await SeedPostingAsync(fixture, "fisc-1", santos.Id, "2026-03", 100m, T0);
        var correction = Correction(enel.Id, posting, InspectionRecalculationOutcome.Applied, 130m, 30m, T0);
        correction.PostingId = Guid.NewGuid();
        var db = fixture.NewContext();

        await new EFInspectionRecalculationStore(db).Invoking(s => s.StageCorrectionAsync(correction))
            .Should().ThrowAsync<InvalidOperationException>();

        db.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task StageCorrectionAsync_Applied_WithoutALedgerRow_Throws()
    {
        using var fixture = new SqliteFixture();
        var enel = await SeedDistribuidoraAsync(fixture);
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", enel.Id);
        var orphan = new FaturamentoPostingRecord
        {
            ServiceOrderId     = "fisc-orphan",
            MunicipioId        = santos.Id,
            Competencia        = "2026-03",
            Mode               = FaturamentoPostingMode.Accumulate,
            DeltaOrBaselineKwh = 100m,
            ResultingKwh       = 100m,
            PostedAt           = T0,
            IsProvisional      = true,
        };
        fixture.Context.FaturamentoPostings.Add(orphan);
        await fixture.Context.SaveChangesAsync();
        var posting = IpBillingMapper.ToDomain(orphan);

        await new EFInspectionRecalculationStore(fixture.NewContext())
            .Invoking(s => s.StageCorrectionAsync(Correction(enel.Id, posting, InspectionRecalculationOutcome.Applied, 130m, 30m, T0)))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task StageCorrectionAsync_Null_Throws()
    {
        using var fixture = new SqliteFixture();

        await new EFInspectionRecalculationStore(fixture.Context).Invoking(s => s.StageCorrectionAsync(null!))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    // ── ExecuteLockedAsync ───────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteLockedAsync_Success_SavesWhatTheWorkStaged_AndReturnsItsResult()
    {
        using var fixture = new SqliteFixture();
        var enel = await SeedDistribuidoraAsync(fixture);
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", enel.Id);
        var posting = await SeedPostingAsync(fixture, "fisc-1", santos.Id, "2026-03", 100m, T0);
        var store = new EFInspectionRecalculationStore(fixture.NewContext());

        var result = await store.ExecuteLockedAsync(enel.Id, async ct =>
        {
            await store.StageCorrectionAsync(
                Correction(enel.Id, posting, InspectionRecalculationOutcome.Applied, 125m, 25m, T0.AddDays(30)), ct);
            return 42;
        });

        result.Should().Be(42);
        var fresh = new EFFaturamentoRepository(fixture.NewContext());
        (await fresh.GetPostingsByOrderAsync("fisc-1")).Single().DeltaOrBaselineKwh.Should().Be(125m);
        (await fresh.GetByMunicipioAndCompetenciaAsync(santos.Id, "2026-03"))!.KwhFaturado.Should().Be(125m);
        (await AllCorrectionsAsync(fixture)).Should().ContainSingle();
    }

    [Fact]
    public async Task ExecuteLockedAsync_WorkThrows_KeepsNothing_AndClearsTheChangeTracker()
    {
        using var fixture = new SqliteFixture();
        var enel = await SeedDistribuidoraAsync(fixture);
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", enel.Id);
        var posting = await SeedPostingAsync(fixture, "fisc-1", santos.Id, "2026-03", 100m, T0);
        var db = fixture.NewContext();
        var store = new EFInspectionRecalculationStore(db);

        var act = () => store.ExecuteLockedAsync<int>(enel.Id, async ct =>
        {
            await store.StageCorrectionAsync(
                Correction(enel.Id, posting, InspectionRecalculationOutcome.Applied, 125m, 25m, T0.AddDays(30)), ct);
            await db.SaveChangesAsync(ct);
            throw new InvalidOperationException("boom");
        });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
        db.ChangeTracker.Entries().Should().BeEmpty();
        var fresh = new EFFaturamentoRepository(fixture.NewContext());
        var unchanged = (await fresh.GetPostingsByOrderAsync("fisc-1")).Single();
        unchanged.DeltaOrBaselineKwh.Should().Be(100m);
        unchanged.IsProvisional.Should().BeTrue();
        (await fresh.GetByMunicipioAndCompetenciaAsync(santos.Id, "2026-03"))!.KwhFaturado.Should().Be(100m);
        (await AllCorrectionsAsync(fixture)).Should().BeEmpty("even a save inside the work is rolled back with the transaction");
    }

    [Fact]
    public async Task ExecuteLockedAsync_NullWork_Throws()
    {
        using var fixture = new SqliteFixture();

        await new EFInspectionRecalculationStore(fixture.Context)
            .Invoking(s => s.ExecuteLockedAsync<int>(Guid.NewGuid(), null!))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    // ── GetCorrectionsPageAsync ──────────────────────────────────────────────

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(1, 0)]
    [InlineData(1, -5)]
    public async Task GetCorrectionsPageAsync_PageOrPageSizeBelowOne_Throws(int page, int pageSize)
    {
        using var fixture = new SqliteFixture();

        await new EFInspectionRecalculationStore(fixture.Context)
            .Invoking(s => s.GetCorrectionsPageAsync(Guid.NewGuid(), page, pageSize))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    // ── RecordRetroactiveWindowAsync ─────────────────────────────────────────

    [Fact]
    public async Task RecordRetroactiveWindowAsync_PostingAddedButNotSaved_SetsTheWindowOnTheTrackedPosting()
    {
        using var fixture = new SqliteFixture();
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", distribuidoraId: null);
        var db = fixture.NewContext();
        var faturamentos = new EFFaturamentoRepository(db);
        await faturamentos.PostOrderCalculationAsync("fisc-1", santos.Id, "2026-03", 100m, FaturamentoPostingMode.Accumulate, T0, isProvisional: true);

        await new EFInspectionRecalculationStore(db).RecordRetroactiveWindowAsync("fisc-1", "2026-03", new InspectionRetroactiveWindow(59, "2026-01"));
        await faturamentos.SaveChangesAsync();

        var stored = (await new EFFaturamentoRepository(fixture.NewContext()).GetPostingsByOrderAsync("fisc-1")).Single();
        stored.RetroactiveDays.Should().Be(59);
        stored.RetroactiveAnchorCompetencia.Should().Be("2026-01");
    }

    [Fact]
    public async Task RecordRetroactiveWindowAsync_SavedPostingNotTracked_LoadsAndUpdatesIt()
    {
        using var fixture = new SqliteFixture();
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", distribuidoraId: null);
        await SeedPostingAsync(fixture, "fisc-1", santos.Id, "2026-03", 100m, T0);
        await SeedPostingAsync(fixture, "fisc-1", santos.Id, "2026-04", 10m, T0);
        var db = fixture.NewContext();

        await new EFInspectionRecalculationStore(db).RecordRetroactiveWindowAsync("fisc-1", "2026-03", new InspectionRetroactiveWindow(0, null));
        await db.SaveChangesAsync();

        var stored = await new EFFaturamentoRepository(fixture.NewContext()).GetPostingsByOrderAsync("fisc-1");
        var march = stored.Single(p => string.Equals(p.Competencia, "2026-03", StringComparison.Ordinal));
        march.RetroactiveDays.Should().Be(0);
        march.RetroactiveAnchorCompetencia.Should().BeNull();
        stored.Single(p => string.Equals(p.Competencia, "2026-04", StringComparison.Ordinal)).RetroactiveDays.Should().BeNull("only the named competência's posting is written");
    }

    [Theory]
    [InlineData("fisc-unknown", "2026-03")]
    [InlineData("fisc-1", "2026-05")]
    public async Task RecordRetroactiveWindowAsync_NoMatchingPosting_IsANoOp(string orderId, string competencia)
    {
        using var fixture = new SqliteFixture();
        var santos = await SeedMunicipioAsync(fixture, "3548500", "Santos", distribuidoraId: null);
        await SeedPostingAsync(fixture, "fisc-1", santos.Id, "2026-03", 100m, T0);
        var db = fixture.NewContext();

        await new EFInspectionRecalculationStore(db).RecordRetroactiveWindowAsync(orderId, competencia, new InspectionRetroactiveWindow(30, "2026-02"));
        await db.SaveChangesAsync();

        db.ChangeTracker.Entries().Should().BeEmpty("nothing matched, so nothing was loaded or changed");
        (await new EFFaturamentoRepository(fixture.NewContext()).GetPostingsByOrderAsync("fisc-1"))
            .Single().RetroactiveDays.Should().BeNull();
    }

    [Fact]
    public async Task RecordRetroactiveWindowAsync_InvalidArguments_Throw()
    {
        using var fixture = new SqliteFixture();
        var store = new EFInspectionRecalculationStore(fixture.Context);
        var window = new InspectionRetroactiveWindow(30, "2026-02");

        await store.Invoking(s => s.RecordRetroactiveWindowAsync(" ", "2026-03", window)).Should().ThrowAsync<ArgumentException>();
        await store.Invoking(s => s.RecordRetroactiveWindowAsync("fisc-1", "", window)).Should().ThrowAsync<ArgumentException>();
        await store.Invoking(s => s.RecordRetroactiveWindowAsync("fisc-1", "2026-03", null!)).Should().ThrowAsync<ArgumentNullException>();
    }
}
