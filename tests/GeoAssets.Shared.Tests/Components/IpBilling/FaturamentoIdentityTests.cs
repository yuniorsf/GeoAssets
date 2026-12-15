using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.IpBilling.FaturamentoLedger;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.UI.Components;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using GeoAssets.Shared.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.IpBilling;

/// <summary>
/// XD01-686: <see cref="FaturamentoLedgerTable"/> names each row's município (the server's name and UF, else the page's
/// label, else <c>common.unknownMunicipio</c>) with the id as a copy badge, and <see cref="FaturamentoRecargaDialog"/>
/// names a skipped line's município the same way — neither ever shows a raw GUID.
/// </summary>
public sealed class FaturamentoIdentityTests : BunitContext
{
    private static readonly Guid Salvador = new("5a1a0d00-0000-4000-8000-000000000686");
    private static readonly Guid Unnamed = new("0d0e0f00-1111-4222-8333-444455556686");
    private const string ServerFailure = "Município '5a1a0d00-0000-4000-8000-000000000686' was not found.";

    private readonly IpBillingClientFakes.FaturamentoClient _client = new();
    private readonly RecordingClipboard _clipboard;

    public FaturamentoIdentityTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton<IFaturamentoRestClient>(_client);
        _clipboard = Services.AddIdBadgeServices();
    }

    private static Faturamento Row(Guid municipioId, string? name = null, string? uf = null) => new()
    {
        MunicipioId = municipioId,
        Competencia = "2026-03",
        KwhFaturado = 120m,
        MunicipioName = name,
        MunicipioUf = uf,
    };

    // ── FaturamentoLedgerTable ───────────────────────────────────────────────

    [Fact]
    public void LedgerTable_ARowTheServerNamed_ShowsItsNameAndUf_AndItsIdAsABadge()
    {
        var cut = Render<FaturamentoLedgerTable>(p => p
            .Add(c => c.Rows, [Row(Salvador, "Salvador", "BA")])
            .Add(c => c.MunicipioLabel, _ => "Page label"));

        var cell = cut.Find("tbody td");
        cell.VisibleText().Should().Contain("Salvador").And.Contain("BA").And.NotContain("Page label");
        cell.ShouldHaveIdBadgeFor(Salvador.ToString());
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void LedgerTable_ARowTheServerDidNotName_IsNamedByThePagesLabel()
    {
        var cut = Render<FaturamentoLedgerTable>(p => p
            .Add(c => c.Rows, [Row(Salvador)])
            .Add(c => c.MunicipioLabel, id => id == Salvador ? "Salvador (BA)" : null));

        var cell = cut.Find("tbody td");
        cell.VisibleText().Should().Contain("Salvador (BA)");
        cell.ShouldHaveIdBadgeFor(Salvador.ToString());
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void LedgerTable_ARowNobodyNames_FallsBackToUnknownMunicipio_WithItsIdAsABadge()
    {
        var cut = Render<FaturamentoLedgerTable>(p => p
            .Add(c => c.Rows, [Row(Unnamed)])
            .Add(c => c.MunicipioLabel, _ => null));

        var cell = cut.Find("tbody td");
        cell.VisibleText().Should().Contain("common.unknownMunicipio");
        cell.ShouldHaveIdBadgeFor(Unnamed.ToString());
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void LedgerTable_WithoutALabelResolver_NeverFallsBackToTheRawId()
    {
        var cut = Render<FaturamentoLedgerTable>(p => p.Add(c => c.Rows, [Row(Unnamed), Row(Salvador, "Salvador", "BA")]));

        cut.VisibleText().Should().Contain("common.unknownMunicipio").And.Contain("Salvador");
        cut.Find("table").ShouldHaveIdBadgeFor(Unnamed.ToString());
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void LedgerTable_ALabelThatIsARawGuid_IsNotShown()
    {
        var cut = Render<FaturamentoLedgerTable>(p => p
            .Add(c => c.Rows, [Row(Unnamed)])
            .Add(c => c.MunicipioLabel, id => id.ToString()));

        cut.Find("tbody td").VisibleText().Should().Contain("common.unknownMunicipio");
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void LedgerTable_ClickingTheBadge_CopiesTheWholeMunicipioId()
    {
        var cut = Render<FaturamentoLedgerTable>(p => p.Add(c => c.Rows, [Row(Salvador, "Salvador", "BA")]));

        cut.Find("tbody td .entity-id-badge").Click();

        _clipboard.Copied.Should().Equal(Salvador.ToString());
    }

    // ── FaturamentoRecargaDialog ─────────────────────────────────────────────

    private IRenderedComponent<FaturamentoRecargaDialog> RenderRecarga(Func<Guid, string?>? label = null) =>
        Render<FaturamentoRecargaDialog>(p => p
            .Add(c => c.Visible, true)
            .Add(c => c.Target, Row(Salvador, "Salvador", "BA"))
            .Add(c => c.MunicipioLabel, label));

    private static void Submit(IRenderedComponent<FaturamentoRecargaDialog> cut) => cut.Find(".dialog-actions .btn-primary").Click();

    [Fact]
    public void Recarga_ASkipTheServerNamed_IsNamedNameSlashUf_WithItsIdAsABadge()
    {
        _client.Recarga = (id, competencia, _) => new FaturamentoBatchResult(
            [], [new FaturamentoBatchSkip(id, competencia, "Faturamento inexistente") { MunicipioName = "Salvador", MunicipioUf = "BA" }]);
        var cut = RenderRecarga(_ => "Page label");

        Submit(cut);

        cut.WaitForAssertion(() => cut.VisibleText().Should().Contain("Salvador/BA"));
        cut.VisibleText().Should().Contain("Faturamento inexistente").And.NotContain("Page label");
        cut.Find(".dialog-box").ShouldHaveIdBadgeFor(Salvador.ToString());
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void Recarga_ASkipTheServerDidNotName_IsNamedByTheCallersLabel()
    {
        _client.Recarga = (_, competencia, _) => new FaturamentoBatchResult([], [new FaturamentoBatchSkip(Unnamed, competencia, "Faturamento inexistente")]);
        var cut = RenderRecarga(id => id == Unnamed ? "Camaçari (BA)" : null);

        Submit(cut);

        cut.WaitForAssertion(() => cut.VisibleText().Should().Contain("Camaçari (BA)"));
        cut.Find(".dialog-box").ShouldHaveIdBadgeFor(Unnamed.ToString());
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void Recarga_ASkipNobodyNames_IsUnknownMunicipio_NeverItsId()
    {
        _client.Recarga = (_, competencia, _) => new FaturamentoBatchResult([], [new FaturamentoBatchSkip(Unnamed, competencia, "Faturamento inexistente")]);
        var cut = RenderRecarga();

        Submit(cut);

        cut.WaitForAssertion(() => cut.VisibleText().Should().Contain("common.unknownMunicipio"));
        cut.Find(".dialog-box").ShouldHaveIdBadgeFor(Unnamed.ToString());
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void Recarga_AnAppliedRowWithoutSkips_ShowsNoBadge()
    {
        _client.Recarga = (id, competencia, kwh) => new FaturamentoBatchResult([new Faturamento { MunicipioId = id, Competencia = competencia, KwhFaturado = kwh }], []);
        var cut = RenderRecarga();

        Submit(cut);

        cut.WaitForAssertion(() => cut.VisibleText().Should().Contain("1 row applied."));
        cut.FindAll(".dialog-box .entity-id-badge").Should().BeEmpty();
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void Recarga_AFailureNamingTheMunicipiosId_IsLocalized_NeverTheRawId()
    {
        _client.Recarga = (_, _, _) => throw new KeyNotFoundException(ServerFailure);
        var cut = RenderRecarga();

        Submit(cut);

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").VisibleText().Should().Contain("admin.ipBilling.faturamento.recargaError"));
        cut.Find(".attribute-errors").VisibleText().Should().Contain(IpBillingErrorTextTests.NotFoundKey);
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void Recarga_AnotherFailureNamingTheMunicipiosId_ShowsItShortened()
    {
        _client.Recarga = (_, _, _) => throw new InvalidOperationException($"Competência closed for {Salvador}.");
        var cut = RenderRecarga();

        Submit(cut);

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").VisibleText().Should().Contain("#5a1a0d00"));
        cut.ShouldShowNoRawGuid();
    }
}
