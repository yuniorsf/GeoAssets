using FluentAssertions;
using GeoAssets.IpBilling.FaturamentoLedger;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Repositories;
using Xunit;

namespace GeoAssets.IpBilling.Tests.FaturamentoLedger;

public class FaturamentoManualEntryServiceTests
{
    private static readonly Guid MunicipioId = Guid.NewGuid();
    private const string Competencia = "2026-03";

    private sealed class FakeFaturamentoRepository : IFaturamentoRepository
    {
        private readonly Dictionary<(Guid, string), Faturamento> _ledger = [];
        public int SaveChangesCallCount { get; private set; }

        public Task<Faturamento?> GetByMunicipioAndCompetenciaAsync(Guid municipioId, string competencia, CancellationToken ct = default) =>
            Task.FromResult(_ledger.TryGetValue((municipioId, competencia), out var f) ? f : null);

        public Task<IReadOnlyList<Faturamento>> GetByMunicipioAsync(Guid municipioId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Faturamento>>(_ledger.Values.Where(f => f.MunicipioId == municipioId).ToList());

        public Task AddAsync(Faturamento faturamento, CancellationToken ct = default)
        {
            _ledger[(faturamento.MunicipioId, faturamento.Competencia)] = faturamento;
            return Task.CompletedTask;
        }

        public Task<Faturamento> PostOrderCalculationAsync(
            string serviceOrderId, Guid municipioId, string competencia, decimal kwhDeltaOrBaseline,
            FaturamentoPostingMode mode, DateTimeOffset postedAt, bool isProvisional = false, CancellationToken ct = default) =>
            throw new NotSupportedException("Not exercised by manual-entry/batch-load/recarga tests.");

        public Task<Faturamento> OverwriteManualEntryAsync(
            Guid municipioId, string competencia, decimal kwhFaturado, string enteredByReference,
            DateTimeOffset postedAt, CancellationToken ct = default)
        {
            var faturamento = new Faturamento
            {
                MunicipioId = municipioId,
                Competencia = competencia,
                KwhFaturado = kwhFaturado,
                CreatedAt = postedAt,
            };
            _ledger[(municipioId, competencia)] = faturamento;
            return Task.FromResult(faturamento);
        }

        public Task<IReadOnlyList<FaturamentoPosting>> GetPostingsByOrderAsync(string serviceOrderId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FaturamentoPosting>>([]);

        public Task SaveChangesAsync(CancellationToken ct = default)
        {
            SaveChangesCallCount++;
            return Task.CompletedTask;
        }
    }

    private static FaturamentoManualEntryService CreateService(FakeFaturamentoRepository repo) =>
        new(repo, new FaturamentoLedgerService(repo), TimeProvider.System);

    [Fact]
    public async Task ManualEntryAsync_NewPair_Inserts()
    {
        var repo = new FakeFaturamentoRepository();
        var service = CreateService(repo);

        var result = await service.ManualEntryAsync(MunicipioId, Competencia, 500m, "operator-1");

        result.KwhFaturado.Should().Be(500m);
        repo.SaveChangesCallCount.Should().Be(1);
    }

    [Fact]
    public async Task ManualEntryAsync_ExistingPair_ThrowsAlreadyPosted()
    {
        var repo = new FakeFaturamentoRepository();
        var service = CreateService(repo);
        await service.ManualEntryAsync(MunicipioId, Competencia, 500m, "operator-1");

        var act = () => service.ManualEntryAsync(MunicipioId, Competencia, 999m, "operator-2");

        await act.Should().ThrowAsync<FaturamentoAlreadyPostedException>();
    }

    [Fact]
    public async Task BatchLoadAsync_MixOfNewAndExistingPairs_InsertsNewAndSkipsExisting()
    {
        var repo = new FakeFaturamentoRepository();
        var service = CreateService(repo);
        var existingMunicipio = Guid.NewGuid();
        await service.ManualEntryAsync(existingMunicipio, Competencia, 100m, "seed");

        var newMunicipio = Guid.NewGuid();
        var result = await service.BatchLoadAsync(
            [
                new FaturamentoBatchItem(newMunicipio, Competencia, 200m),
                new FaturamentoBatchItem(existingMunicipio, Competencia, 999m),
            ],
            "batch-operator");

        result.Applied.Should().ContainSingle(f => f.MunicipioId == newMunicipio && f.KwhFaturado == 200m);
        result.Skipped.Should().ContainSingle(s => s.MunicipioId == existingMunicipio && s.Reason == "Faturamento já cadastrado");

        // The existing pair's value must be untouched by the skip.
        var untouched = await repo.GetByMunicipioAndCompetenciaAsync(existingMunicipio, Competencia);
        untouched!.KwhFaturado.Should().Be(100m);
    }

    [Fact]
    public async Task RecargaAsync_MixOfExistingAndMissingPairs_UpdatesExistingAndSkipsMissing()
    {
        var repo = new FakeFaturamentoRepository();
        var service = CreateService(repo);
        var existingMunicipio = Guid.NewGuid();
        await service.ManualEntryAsync(existingMunicipio, Competencia, 100m, "seed");

        var missingMunicipio = Guid.NewGuid();
        var result = await service.RecargaAsync(
            [
                new FaturamentoBatchItem(existingMunicipio, Competencia, 777m),
                new FaturamentoBatchItem(missingMunicipio, Competencia, 200m),
            ],
            "recarga-operator");

        result.Applied.Should().ContainSingle(f => f.MunicipioId == existingMunicipio && f.KwhFaturado == 777m);
        result.Skipped.Should().ContainSingle(s => s.MunicipioId == missingMunicipio && s.Reason == "Faturamento inexistente");

        // The missing pair must not have been created by the skip.
        var stillMissing = await repo.GetByMunicipioAndCompetenciaAsync(missingMunicipio, Competencia);
        stillMissing.Should().BeNull();
    }

    // ── XD01-683: the answers name their municípios, all read in one batch ──

    private static readonly Municipio SaoPaulo = new() { Id = Guid.NewGuid(), IbgeCode = "3550308", Name = "São Paulo", Uf = "SP", DistribuidoraOrganizationId = Guid.NewGuid() };
    private static readonly Municipio Campinas = new() { Id = Guid.NewGuid(), IbgeCode = "3509502", Name = "Campinas", Uf = "SP", DistribuidoraOrganizationId = Guid.NewGuid() };
    private static readonly Municipio Salvador = new() { Id = Guid.NewGuid(), IbgeCode = "2927408", Name = "Salvador", Uf = "BA", DistribuidoraOrganizationId = Guid.NewGuid() };

    /// <summary>
    /// Knows <paramref name="municipios"/>; counts its single and batch reads. <paramref name="batched"/> false leaves
    /// <see cref="IMunicipioRepository.GetByIdsAsync"/> to the interface's default member, which reads one per distinct id.
    /// </summary>
    private sealed class CountingMunicipioRepository(bool batched, params Municipio[] municipios) : IMunicipioRepository
    {
        public int SingleReads { get; private set; }
        public List<IReadOnlyCollection<Guid>> BatchReads { get; } = [];

        public Task<Municipio?> GetByIdAsync(Guid id, CancellationToken ct = default)
        {
            SingleReads++;
            return Task.FromResult(municipios.FirstOrDefault(m => m.Id == id));
        }

        public Task<IReadOnlyList<Municipio>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
        {
            if (!batched) return ((IMunicipioRepository)new DefaultBatch(this)).GetByIdsAsync(ids, ct);

            BatchReads.Add([.. ids]);
            return Task.FromResult<IReadOnlyList<Municipio>>([.. municipios.Where(m => ids.Contains(m.Id))]);
        }

        public Task<Municipio?> GetByIbgeCodeAsync(string ibgeCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Municipio>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(Municipio municipio, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(Municipio municipio, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>A repository that does not override <see cref="IMunicipioRepository.GetByIdsAsync"/>: its single reads are the inner one's.</summary>
    private sealed class DefaultBatch(CountingMunicipioRepository inner) : IMunicipioRepository
    {
        public Task<Municipio?> GetByIdAsync(Guid id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);
        public Task<Municipio?> GetByIbgeCodeAsync(string ibgeCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Municipio>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(Municipio municipio, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(Municipio municipio, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private static FaturamentoManualEntryService CreateService(FakeFaturamentoRepository repo, IMunicipioRepository municipios) =>
        new(repo, new FaturamentoLedgerService(repo), TimeProvider.System, municipios);

    [Fact]
    public async Task BatchLoadAsync_NamesTheMunicipioOfEveryAppliedRowAndSkip_InOneBatchRead()
    {
        var repo = new FakeFaturamentoRepository();
        await CreateService(repo).ManualEntryAsync(SaoPaulo.Id, Competencia, 100m, "seed");
        await CreateService(repo).ManualEntryAsync(Campinas.Id, Competencia, 100m, "seed");
        var municipios = new CountingMunicipioRepository(batched: true, SaoPaulo, Campinas, Salvador);
        var unknown = Guid.NewGuid();

        var result = await CreateService(repo, municipios).BatchLoadAsync(
            [
                new FaturamentoBatchItem(SaoPaulo.Id, Competencia, 999m),
                new FaturamentoBatchItem(Campinas.Id, Competencia, 999m),
                new FaturamentoBatchItem(Salvador.Id, Competencia, 300m),
                new FaturamentoBatchItem(SaoPaulo.Id, "2026-04", 200m),
                new FaturamentoBatchItem(unknown, Competencia, 1m),
            ],
            "batch-operator");

        result.Skipped.Select(s => (s.MunicipioId, s.MunicipioName, s.MunicipioUf)).Should().BeEquivalentTo(
        [
            (SaoPaulo.Id, (string?)"São Paulo", (string?)"SP"),
            (Campinas.Id, (string?)"Campinas", (string?)"SP"),
        ]);
        result.Applied.Select(f => (f.MunicipioId, f.MunicipioName, f.MunicipioUf)).Should().BeEquivalentTo(
        [
            (Salvador.Id, (string?)"Salvador", (string?)"BA"),
            (SaoPaulo.Id, (string?)"São Paulo", (string?)"SP"),
            (unknown, (string?)null, (string?)null),
        ]);
        municipios.BatchReads.Should().ContainSingle("every município of the answer is read in one batch");
        municipios.BatchReads[0].Should().OnlyHaveUniqueItems().And.BeEquivalentTo([SaoPaulo.Id, Campinas.Id, Salvador.Id, unknown]);
        municipios.SingleReads.Should().Be(0, "no município is read one by one");
    }

    [Fact]
    public async Task RecargaAsync_NamesTheMunicipioOfEveryAppliedRow_AndLeavesAnUnknownSkipUnnamed_InOneBatchRead()
    {
        var repo = new FakeFaturamentoRepository();
        await CreateService(repo).ManualEntryAsync(SaoPaulo.Id, Competencia, 100m, "seed");
        var municipios = new CountingMunicipioRepository(batched: true, SaoPaulo, Salvador);
        var unknown = Guid.NewGuid();

        var result = await CreateService(repo, municipios).RecargaAsync(
            [
                new FaturamentoBatchItem(SaoPaulo.Id, Competencia, 777m),
                new FaturamentoBatchItem(Salvador.Id, Competencia, 1m),
                new FaturamentoBatchItem(unknown, Competencia, 1m),
            ],
            "recarga-operator");

        result.Applied.Should().ContainSingle().Which.MunicipioName.Should().Be("São Paulo");
        result.Skipped.Single(s => s.MunicipioId == Salvador.Id).MunicipioUf.Should().Be("BA");
        var unnamed = result.Skipped.Single(s => s.MunicipioId == unknown);
        unnamed.MunicipioName.Should().BeNull();
        unnamed.MunicipioUf.Should().BeNull();
        unnamed.Reason.Should().Be("Faturamento inexistente");
        municipios.BatchReads.Should().ContainSingle();
        municipios.SingleReads.Should().Be(0);
    }

    [Fact]
    public async Task ManualEntryAsync_NamesTheMunicipioOfTheEntry()
    {
        var municipios = new CountingMunicipioRepository(batched: true, SaoPaulo);

        var result = await CreateService(new FakeFaturamentoRepository(), municipios).ManualEntryAsync(SaoPaulo.Id, Competencia, 500m, "operator-1");

        result.MunicipioName.Should().Be("São Paulo");
        result.MunicipioUf.Should().Be("SP");
        (municipios.BatchReads.Count + municipios.SingleReads).Should().Be(1);
    }

    [Fact]
    public async Task WithoutAMunicipioRepository_NothingIsNamed()
    {
        var repo = new FakeFaturamentoRepository();
        var service = CreateService(repo);
        await service.ManualEntryAsync(SaoPaulo.Id, Competencia, 100m, "seed");

        var result = await service.BatchLoadAsync(
            [new FaturamentoBatchItem(SaoPaulo.Id, Competencia, 1m), new FaturamentoBatchItem(Campinas.Id, Competencia, 1m)], "batch-operator");

        result.Skipped.Should().ContainSingle().Which.MunicipioName.Should().BeNull();
        result.Applied.Should().ContainSingle().Which.MunicipioName.Should().BeNull();
    }

    [Fact]
    public async Task GetByIdsAsync_DefaultMember_ReadsEachDistinctIdOnce_AndLeavesUnknownOnesOut()
    {
        var municipios = new CountingMunicipioRepository(batched: false, SaoPaulo, Campinas);
        IMunicipioRepository sut = new DefaultBatch(municipios);

        var found = await sut.GetByIdsAsync([SaoPaulo.Id, Campinas.Id, SaoPaulo.Id, Guid.NewGuid()]);

        found.Select(m => m.Name).Should().BeEquivalentTo(["São Paulo", "Campinas"]);
        municipios.SingleReads.Should().Be(3, "one read per distinct id: two known, one unknown");
    }

    [Fact]
    public async Task GetByIdsAsync_DefaultMember_NoIds_ReadsNothing()
    {
        var municipios = new CountingMunicipioRepository(batched: false, SaoPaulo);
        IMunicipioRepository sut = new DefaultBatch(municipios);

        var found = await sut.GetByIdsAsync([]);

        found.Should().BeEmpty();
        municipios.SingleReads.Should().Be(0);
    }
}
