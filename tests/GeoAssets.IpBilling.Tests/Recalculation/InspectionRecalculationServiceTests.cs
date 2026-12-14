using FluentAssertions;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Recalculation;
using GeoAssets.IpBilling.Tests.Calculation;
using Xunit;

namespace GeoAssets.IpBilling.Tests.Recalculation;

/// <summary>Covers <see cref="InspectionRecalculationService"/> (XD01-320).</summary>
public class InspectionRecalculationServiceTests
{
    private const string Competencia = "2027-01"; // 31 days
    private const string RequestedBy = "user-1";
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PostedAt = new(2027, 2, 3, 10, 0, 0, TimeSpan.Zero);

    private readonly Guid _distribuidoraId = Guid.NewGuid();
    private readonly Municipio _municipio;
    private readonly FakeDistribuidoraReader _distribuidoras = new();
    private readonly FakeDistribuidoraChart _chart = new();
    private readonly FakeLevantamentoRepository _levantamentos = new();
    private readonly FakeLineSource _lines = new();
    private readonly InMemoryRecalculationStore _store = new();
    private FakeLampTypeRepository _standardChart = new((LampTypeCode.VS, 100, 0m));

    public InspectionRecalculationServiceTests()
    {
        _distribuidoras.With(new Distribuidora { Id = _distribuidoraId, OrganizationId = Guid.NewGuid(), Name = "Distribuidora" });
        _municipio = NewMunicipio(_distribuidoraId);
        _store.Municipios.Add(_municipio);
    }

    private static Municipio NewMunicipio(Guid? distribuidoraId) => new()
    {
        IbgeCode = "3550308",
        Name = "Teste",
        Uf = "SP",
        DistribuidoraOrganizationId = Guid.NewGuid(),
        DistribuidoraId = distribuidoraId,
    };

    private InspectionRecalculationService NewSut() => new(
        _distribuidoras,
        new InspectionChartSources(_chart, _standardChart, _levantamentos),
        _lines,
        _store,
        new FixedTimeProvider(Now));

    private void WithChart(decimal totalBilledW = 120m) =>
        _chart.With(_distribuidoraId, LampTypeCode.VS, (int)totalBilledW, 0m);

    private static InspectionPointEntry Lampless(int quantity, bool retro = false) => new(quantity, 1, false, retro);

    private static decimal JanuaryKwh(int quantity, decimal totalBilledW) =>
        IpEnergyMath.Round(IpEnergyMath.Kwh(quantity, totalBilledW, IpEnergyMath.NormalLampDailyHours, 31));

    private FaturamentoPosting AddPosting(
        string orderId,
        decimal kwh,
        IReadOnlyList<InspectionPointEntry>? entries = null,
        FaturamentoPostingMode mode = FaturamentoPostingMode.Accumulate,
        DateTimeOffset? postedAt = null,
        string competencia = Competencia,
        Municipio? municipio = null,
        int? retroactiveDays = 0)
    {
        var posting = new FaturamentoPosting
        {
            ServiceOrderId = orderId,
            MunicipioId = (municipio ?? _municipio).Id,
            Competencia = competencia,
            Mode = mode,
            DeltaOrBaselineKwh = kwh,
            PostedAt = postedAt ?? PostedAt,
            IsProvisional = mode == FaturamentoPostingMode.Accumulate,
            RetroactiveDays = mode == FaturamentoPostingMode.Accumulate ? retroactiveDays : null,
        };
        _store.Postings.Add(posting);
        if (entries is not null)
        {
            _lines.Entries[orderId] = entries;
        }

        return posting;
    }

    // ── Distribuidora guard ───────────────────────────────────────────────────

    [Fact]
    public async Task UnknownDistribuidora_PreviewAndApplyThrowKeyNotFound()
    {
        var sut = NewSut();

        await sut.Invoking(s => s.PreviewAsync(Guid.NewGuid())).Should().ThrowAsync<KeyNotFoundException>();
        await sut.Invoking(s => s.ApplyAsync(Guid.NewGuid(), "token", RequestedBy)).Should().ThrowAsync<KeyNotFoundException>();
        _store.LockedDistribuidoras.Should().BeEmpty();
    }

    [Theory]
    [InlineData("", RequestedBy)]
    [InlineData(" ", RequestedBy)]
    [InlineData("token", "")]
    [InlineData("token", " ")]
    public Task ApplyAsync_BlankTokenOrRequester_Throws(string token, string requestedBy) =>
        NewSut().Invoking(s => s.ApplyAsync(_distribuidoraId, token, requestedBy)).Should().ThrowAsync<ArgumentException>();

    // ── Preview ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Preview_NoMunicipios_IsEmptyWithoutErrors()
    {
        WithChart();
        _store.Municipios.Clear();

        var preview = await NewSut().PreviewAsync(_distribuidoraId);

        preview.Items.Should().BeEmpty();
        preview.HasErrors.Should().BeFalse();
        preview.Token.Should().Be(InspectionRecalculationService.ComputeToken([], null));
        _store.LastLimit.Should().BeNull("no posting is read without a Município");
    }

    [Fact]
    public async Task Preview_NoChart_BlocksTheRun()
    {
        AddPosting("fisc-1", JanuaryKwh(10, 100m), [Lampless(10)]);

        var preview = await NewSut().PreviewAsync(_distribuidoraId);

        preview.BlockingError.Should().Be(InspectionRecalculationService.NoChart);
        preview.HasErrors.Should().BeTrue();
        preview.Items.Should().ContainSingle().Which.Outcome.Should().Be(InspectionRecalculationOutcome.Unchanged,
            "the standard chart still converts it");
    }

    [Fact]
    public async Task Preview_RecomputesWithTheRealChartMean_Applied()
    {
        WithChart(120m);
        var posting = AddPosting("fisc-1", JanuaryKwh(10, 100m), [Lampless(10)]);

        var preview = await NewSut().PreviewAsync(_distribuidoraId);

        var item = preview.Items.Should().ContainSingle().Subject;
        item.PostingId.Should().Be(posting.Id);
        item.ServiceOrderId.Should().Be("fisc-1");
        item.MunicipioId.Should().Be(_municipio.Id);
        item.Competencia.Should().Be(Competencia);
        item.WasProvisional.Should().BeTrue();
        item.Outcome.Should().Be(InspectionRecalculationOutcome.Applied);
        item.OldKwh.Should().Be(JanuaryKwh(10, 100m));
        item.NewKwh.Should().Be(JanuaryKwh(10, 120m));
        item.DifferenceKwh.Should().Be(IpEnergyMath.Round(JanuaryKwh(10, 120m) - JanuaryKwh(10, 100m)));
        item.StandardWattsPerPoint.Should().Be(120m);
        item.ErrorCode.Should().BeNull();
        preview.HasErrors.Should().BeFalse();
        _store.LastLimit.Should().Be(InspectionRecalculationService.MaxPostingsPerRun + 1);
    }

    [Fact]
    public async Task Preview_SameKwh_Unchanged()
    {
        WithChart(120m);
        AddPosting("fisc-1", JanuaryKwh(10, 120m), [Lampless(10)]);

        var item = (await NewSut().PreviewAsync(_distribuidoraId)).Items.Single();

        item.Outcome.Should().Be(InspectionRecalculationOutcome.Unchanged);
        item.DifferenceKwh.Should().Be(0m);
    }

    [Theory]
    [InlineData(FaturamentoPostingMode.Set)]
    [InlineData(FaturamentoPostingMode.Overwrite)]
    public async Task Preview_LaterSetOrOverwriteInTheSameCompetencia_Superseded(FaturamentoPostingMode mode)
    {
        WithChart(120m);
        AddPosting("fisc-1", JanuaryKwh(10, 100m), [Lampless(10)]);
        AddPosting("lev-old", 1m, mode: mode, postedAt: PostedAt.AddDays(1));
        var latest = AddPosting("lev-new", 2m, mode: mode, postedAt: PostedAt.AddDays(2));

        var item = (await NewSut().PreviewAsync(_distribuidoraId)).Items.Single();

        item.Outcome.Should().Be(InspectionRecalculationOutcome.Superseded);
        item.SupersededByPostingId.Should().Be(latest.Id);
        item.NewKwh.Should().Be(JanuaryKwh(10, 120m));
        item.DifferenceKwh.Should().Be(0m);
    }

    [Fact]
    public async Task Preview_EarlierSetOrOtherCompetenciaOrAccumulate_DoesNotSupersede()
    {
        WithChart(120m);
        AddPosting("fisc-1", JanuaryKwh(10, 100m), [Lampless(10)]);
        AddPosting("lev-earlier", 1m, mode: FaturamentoPostingMode.Set, postedAt: PostedAt.AddDays(-1));
        AddPosting("lev-other-month", 1m, mode: FaturamentoPostingMode.Set, postedAt: PostedAt.AddDays(1), competencia: "2027-02");
        AddPosting("ofi-later", JanuaryKwh(5, 120m), [Lampless(5)], postedAt: PostedAt.AddDays(1));

        var items = (await NewSut().PreviewAsync(_distribuidoraId)).Items;

        items.Should().HaveCount(2, "only Accumulate postings are recalculated");
        items.Single(i => string.Equals(i.ServiceOrderId, "fisc-1", StringComparison.Ordinal)).Outcome.Should().Be(InspectionRecalculationOutcome.Applied);
        items.Single(i => string.Equals(i.ServiceOrderId, "ofi-later", StringComparison.Ordinal)).Outcome.Should().Be(InspectionRecalculationOutcome.Unchanged);
    }

    [Fact]
    public async Task Preview_LaterSetOfAnotherMunicipio_DoesNotSupersede()
    {
        WithChart(120m);
        var other = NewMunicipio(_distribuidoraId);
        _store.Municipios.Add(other);
        AddPosting("fisc-1", JanuaryKwh(10, 100m), [Lampless(10)]);
        AddPosting("lev-other", 1m, mode: FaturamentoPostingMode.Set, postedAt: PostedAt.AddDays(1), municipio: other);

        var item = (await NewSut().PreviewAsync(_distribuidoraId)).Items.Single();

        item.Outcome.Should().Be(InspectionRecalculationOutcome.Applied);
    }

    [Fact]
    public async Task Preview_OnlyTheDistribuidorasMunicipios()
    {
        WithChart(120m);
        var elsewhere = NewMunicipio(Guid.NewGuid());
        _store.Municipios.Add(elsewhere);
        AddPosting("fisc-1", JanuaryKwh(10, 100m), [Lampless(10)]);
        AddPosting("fisc-elsewhere", JanuaryKwh(10, 100m), [Lampless(10)], municipio: elsewhere);

        var items = (await NewSut().PreviewAsync(_distribuidoraId)).Items;

        items.Should().ContainSingle().Which.ServiceOrderId.Should().Be("fisc-1");
    }

    [Fact]
    public async Task Preview_StoredWindow_IsKept()
    {
        WithChart(120m);
        _levantamentos.WithValidated(_municipio.Id, "2026-12");
        AddPosting("fisc-1", 0m, [Lampless(10, retro: true)], retroactiveDays: 61).RetroactiveAnchorCompetencia = "2026-11";

        var item = (await NewSut().PreviewAsync(_distribuidoraId)).Items.Single();

        item.OldWindow.Should().Be(new InspectionRetroactiveWindow(61, "2026-11"));
        item.NewWindow.Should().Be(item.OldWindow);
        var expected = InspectionKwhConverter.Convert([Lampless(10, retro: true)], new InspectionLampChart(new Dictionary<(LampTypeCode, int), decimal>(), 120m), 31, 61);
        item.NewKwh.Should().Be(expected.DeltaKwh);
    }

    [Fact]
    public async Task Preview_NoStoredWindow_RecomputesFromTheValidatedLevantamentos()
    {
        WithChart(120m);
        _levantamentos.WithValidated(_municipio.Id, "2026-11");
        AddPosting("fisc-1", 0m, [Lampless(10, retro: true)], retroactiveDays: null);

        var item = (await NewSut().PreviewAsync(_distribuidoraId)).Items.Single();

        item.OldWindow.Should().BeNull("the old window is unknown");
        item.NewWindow.Should().Be(new InspectionRetroactiveWindow(61, "2026-11"));
    }

    [Fact]
    public async Task Preview_LinesNotFound_IsAnItemError()
    {
        WithChart();
        AddPosting("fisc-missing", 1m);

        var preview = await NewSut().PreviewAsync(_distribuidoraId);

        var item = preview.Items.Single();
        item.ErrorCode.Should().Be(InspectionRecalculationService.LinesNotFound);
        item.ErrorMessage.Should().Contain("fisc-missing");
        item.Outcome.Should().BeNull();
        item.NewKwh.Should().BeNull();
        item.NewWindow.Should().BeNull();
        preview.HasErrors.Should().BeTrue();
        preview.BlockingError.Should().BeNull();
    }

    [Fact]
    public async Task Preview_InconsistentLines_IsAnItemError()
    {
        WithChart();
        AddPosting("fisc-1", 1m);
        _lines.Entries["fisc-1"] = null;

        var item = (await NewSut().PreviewAsync(_distribuidoraId)).Items.Single();

        item.ErrorCode.Should().Be(InspectionRecalculationService.LinesInconsistent);
        item.OldWindow.Should().Be(new InspectionRetroactiveWindow(0, null));
    }

    [Fact]
    public async Task Preview_LampInNeitherChart_IsAnItemError()
    {
        WithChart();
        AddPosting("fisc-1", 1m, [new InspectionPointEntry(1, 1, false, false, LampTypeCode.VM, 250)]);

        var item = (await NewSut().PreviewAsync(_distribuidoraId)).Items.Single();

        item.ErrorCode.Should().Be(InspectionRecalculationService.LampNotInChart);
    }

    [Fact]
    public async Task Preview_NoChartAtAll_StandardWattageUnavailable()
    {
        _standardChart = new FakeLampTypeRepository();
        AddPosting("fisc-1", 1m, [Lampless(1)]);

        var preview = await NewSut().PreviewAsync(_distribuidoraId);

        preview.Items.Single().ErrorCode.Should().Be(InspectionRecalculationService.StandardWattageUnavailable);
        preview.BlockingError.Should().Be(InspectionRecalculationService.NoChart);
    }

    [Fact]
    public async Task Preview_TooManyPostings_BlocksWithoutItems()
    {
        WithChart();
        for (var i = 0; i <= InspectionRecalculationService.MaxPostingsPerRun; i++)
        {
            AddPosting($"fisc-{i}", 0m, postedAt: PostedAt.AddSeconds(i));
        }

        var preview = await NewSut().PreviewAsync(_distribuidoraId);

        preview.BlockingError.Should().Be(InspectionRecalculationService.TooManyPostings);
        preview.Items.Should().BeEmpty();
        preview.HasErrors.Should().BeTrue();
    }

    // ── Apply ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Apply_PostsTheDifferenceAndWritesOneCorrectionPerItem()
    {
        WithChart(120m);
        var applied = AddPosting("fisc-1", JanuaryKwh(10, 100m), [Lampless(10)]);
        var unchanged = AddPosting("ofi-1", JanuaryKwh(5, 120m), [Lampless(5)], postedAt: PostedAt.AddHours(1));
        var superseded = AddPosting("fisc-2", JanuaryKwh(2, 100m), [Lampless(2)], competencia: "2027-02", retroactiveDays: null);
        var set = AddPosting("lev-1", 1m, mode: FaturamentoPostingMode.Set, postedAt: PostedAt.AddDays(1), competencia: "2027-02");
        var sut = NewSut();
        var preview = await sut.PreviewAsync(_distribuidoraId);

        var run = await sut.ApplyAsync(_distribuidoraId, preview.Token, RequestedBy);

        run.DistribuidoraId.Should().Be(_distribuidoraId);
        run.AppliedAt.Should().Be(Now);
        run.Items.Should().BeEquivalentTo(preview.Items);
        _store.LockedDistribuidoras.Should().Equal(_distribuidoraId);

        var difference = IpEnergyMath.Round(JanuaryKwh(10, 120m) - JanuaryKwh(10, 100m));
        _store.Ledger.Should().ContainSingle().Which.Should().Be(
            new KeyValuePair<(Guid, string), decimal>((_municipio.Id, Competencia), difference));
        applied.DeltaOrBaselineKwh.Should().Be(JanuaryKwh(10, 120m));
        unchanged.DeltaOrBaselineKwh.Should().Be(JanuaryKwh(5, 120m));
        superseded.DeltaOrBaselineKwh.Should().Be(JanuaryKwh(2, 100m));
        new[] { applied, unchanged, superseded }.Should().OnlyContain(p => !p.IsProvisional && p.RetroactiveDays == 0);

        _store.Corrections.Should().HaveCount(3).And.OnlyContain(c =>
            c.RunId == run.RunId && c.DistribuidoraId == _distribuidoraId && string.Equals(c.RequestedBy, RequestedBy, StringComparison.Ordinal) && c.AppliedAt == Now);
        var supersededRow = _store.Corrections.Single(c => c.PostingId == superseded.Id);
        supersededRow.Outcome.Should().Be(InspectionRecalculationOutcome.Superseded);
        supersededRow.SupersededByPostingId.Should().Be(set.Id);
        supersededRow.OldRetroactiveDays.Should().BeNull();
        supersededRow.OldAnchorCompetencia.Should().BeNull();
        supersededRow.NewRetroactiveDays.Should().Be(0);
        var appliedRow = _store.Corrections.Single(c => c.PostingId == applied.Id);
        appliedRow.Should().BeEquivalentTo(new
        {
            ServiceOrderId = "fisc-1",
            MunicipioId = _municipio.Id,
            Competencia,
            Outcome = InspectionRecalculationOutcome.Applied,
            WasProvisional = true,
            OldKwh = JanuaryKwh(10, 100m),
            NewKwh = JanuaryKwh(10, 120m),
            DifferenceKwh = difference,
            OldRetroactiveDays = (int?)0,
            NewRetroactiveDays = 0,
            StandardWattsPerPoint = (decimal?)120m,
        });
    }

    [Fact]
    public async Task Apply_TwiceInARow_SecondRunPostsNothing()
    {
        WithChart(120m);
        AddPosting("fisc-1", JanuaryKwh(10, 100m), [Lampless(10)]);
        var sut = NewSut();
        await sut.ApplyAsync(_distribuidoraId, (await sut.PreviewAsync(_distribuidoraId)).Token, RequestedBy);
        var ledgerAfterFirst = _store.Ledger.Single().Value;

        var second = await sut.PreviewAsync(_distribuidoraId);
        await sut.ApplyAsync(_distribuidoraId, second.Token, RequestedBy);

        second.Items.Single().Outcome.Should().Be(InspectionRecalculationOutcome.Unchanged);
        second.Items.Single().WasProvisional.Should().BeFalse();
        _store.Ledger.Single().Value.Should().Be(ledgerAfterFirst);
        _store.Corrections.Should().HaveCount(2);
    }

    [Fact]
    public async Task Apply_ChangedSincePreview_ThrowsStaleWithTheCurrentResult()
    {
        WithChart(120m);
        var posting = AddPosting("fisc-1", JanuaryKwh(10, 100m), [Lampless(10)]);
        var sut = NewSut();
        var preview = await sut.PreviewAsync(_distribuidoraId);
        _store.OnLock = () => posting.DeltaOrBaselineKwh = 7m;

        var ex = (await sut.Invoking(s => s.ApplyAsync(_distribuidoraId, preview.Token, RequestedBy))
            .Should().ThrowAsync<InspectionRecalculationStaleException>()).Which;

        ex.Current.Should().NotBeNull();
        ex.Current!.Token.Should().NotBe(preview.Token);
        ex.Current.Items.Single().OldKwh.Should().Be(7m);
        _store.Corrections.Should().BeEmpty();
        _store.Ledger.Should().BeEmpty();
    }

    [Fact]
    public async Task Apply_WithErrors_ThrowsBlocked_EvenWithTheMatchingToken()
    {
        WithChart();
        AddPosting("fisc-missing", 1m);
        var sut = NewSut();
        var preview = await sut.PreviewAsync(_distribuidoraId);

        var ex = (await sut.Invoking(s => s.ApplyAsync(_distribuidoraId, preview.Token, RequestedBy))
            .Should().ThrowAsync<InspectionRecalculationBlockedException>()).Which;

        ex.Preview.Should().BeEquivalentTo(preview);
        _store.Corrections.Should().BeEmpty();
    }

    [Fact]
    public async Task Apply_NoChart_ThrowsBlocked()
    {
        AddPosting("fisc-1", JanuaryKwh(10, 100m), [Lampless(10)]);
        var sut = NewSut();
        var preview = await sut.PreviewAsync(_distribuidoraId);

        await sut.Invoking(s => s.ApplyAsync(_distribuidoraId, preview.Token, RequestedBy))
            .Should().ThrowAsync<InspectionRecalculationBlockedException>();
    }

    // ── Corrections page ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 0)]
    public Task GetCorrectionsPageAsync_InvalidPaging_Throws(int page, int pageSize) =>
        NewSut().Invoking(s => s.GetCorrectionsPageAsync(_distribuidoraId, page, pageSize))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();

    [Fact]
    public async Task GetCorrectionsPageAsync_ReadsTheStore()
    {
        WithChart(120m);
        AddPosting("fisc-1", JanuaryKwh(10, 100m), [Lampless(10)]);
        var sut = NewSut();
        await sut.ApplyAsync(_distribuidoraId, (await sut.PreviewAsync(_distribuidoraId)).Token, RequestedBy);

        var page = await sut.GetCorrectionsPageAsync(_distribuidoraId, 1, 10);

        page.TotalCount.Should().Be(1);
        page.Items.Should().ContainSingle().Which.ServiceOrderId.Should().Be("fisc-1");
    }

    // ── Token ─────────────────────────────────────────────────────────────────

    [Fact]
    public void ComputeToken_IgnoresItemOrder_AndCoversTheBlockingError()
    {
        var a = Item(Guid.NewGuid(), 1m);
        var b = Item(Guid.NewGuid(), 2m);

        InspectionRecalculationService.ComputeToken([a, b], null)
            .Should().Be(InspectionRecalculationService.ComputeToken([b, a], null));
        InspectionRecalculationService.ComputeToken([a, b], null)
            .Should().NotBe(InspectionRecalculationService.ComputeToken([a, b], InspectionRecalculationService.NoChart));
        InspectionRecalculationService.ComputeToken([a], null)
            .Should().NotBe(InspectionRecalculationService.ComputeToken([a with { NewKwh = 3m }], null));
        InspectionRecalculationService.ComputeToken([a], null)
            .Should().NotBe(InspectionRecalculationService.ComputeToken([a with { ErrorCode = "x" }], null));
        InspectionRecalculationService.ComputeToken([a], null).Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public void ComputeToken_NullItems_Throws()
    {
        var act = () => InspectionRecalculationService.ComputeToken(null!, null);

        act.Should().Throw<ArgumentNullException>();
    }

    private static InspectionRecalculationItem Item(Guid id, decimal newKwh) => new(
        id, "o", Guid.Empty, Competencia, false, 0m, newKwh, newKwh, InspectionRecalculationOutcome.Applied,
        null, new InspectionRetroactiveWindow(0, null), 1m, null);
}
