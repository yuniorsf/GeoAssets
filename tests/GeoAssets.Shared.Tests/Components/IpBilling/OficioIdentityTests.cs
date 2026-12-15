using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.IpBilling.Oficio;
using GeoAssets.IpBilling.UI.Components;
using GeoAssets.IpBilling.Workflow;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using GeoAssets.Shared.Tests.TestSupport;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.IpBilling;

/// <summary>
/// XD01-686: <see cref="OficioUploadPanel"/>'s duplicate-número conflict is a localized alert naming the município, the
/// número and the order holding it, with that order's id as a copy badge — never the server's message nor a raw GUID —
/// and <see cref="OficioDetail"/>'s header carries the número beside the order's title and the order's id as a badge.
/// </summary>
public sealed class OficioIdentityTests : BunitContext
{
    private const string OrderId = "0f1c10a0-2b3c-4d5e-8f6a-7b8c9d0e1f2a";
    private const string ExistingOrderId = "e1d2c3b4-a5f6-4789-8abc-def012345686";
    private static readonly Guid MunicipioId = new("3c4d5e6f-7a8b-4c9d-8e0f-1a2b3c4d5e6f");

    private static readonly string ServerMessage =
        $"Número de ofício '123/2026' already belongs to order '{ExistingOrderId}' for município '{MunicipioId}'.";

    private readonly IpBillingClientFakes.OficioClient _client = new();
    private readonly RecordingClipboard _clipboard;

    public OficioIdentityTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton<IOficioRestClient>(_client);
        _clipboard = Services.AddIdBadgeServices();
    }

    private static OficioDuplicateNumeroRejectedException Conflict(string? municipioName, string? existingTitle) =>
        new(ServerMessage, MunicipioId, "123/2026", ExistingOrderId)
        {
            MunicipioName = municipioName,
            ExistingOrderTitle = existingTitle,
        };

    private IRenderedComponent<OficioUploadPanel> UploadIntoConflict(OficioDuplicateNumeroRejectedException conflict)
    {
        _client.Upload = _ => throw conflict;
        var cut = Render<OficioUploadPanel>(p => p.Add(c => c.OrderId, OrderId));
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("planilha", "oficio.xlsx"));
        cut.WaitForAssertion(() => cut.Find(".oficio-duplicate-numero").Should().NotBeNull());
        return cut;
    }

    // ── OficioUploadPanel: duplicate número ──────────────────────────────────

    [Fact]
    public void DuplicateNumero_NamesTheMunicipioTheNumeroAndTheHoldingOrder_WithItsIdAsABadge()
    {
        var cut = UploadIntoConflict(Conflict("Salvador", "Ofício fevereiro"));

        var alert = cut.Find(".oficio-duplicate-numero");
        alert.VisibleText().Should().Contain(OficioUploadPanel.DuplicateNumeroKey)
            .And.Contain("Salvador")
            .And.Contain("123/2026")
            .And.Contain("Ofício fevereiro");
        alert.ShouldHaveIdBadgeFor(ExistingOrderId);
        cut.VisibleText().Should().NotContain("already belongs to order", "the server's own message is never shown");
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void DuplicateNumero_WithoutNames_FallsBackToUnknownMunicipioAndAnotherOrder()
    {
        var cut = UploadIntoConflict(Conflict(municipioName: null, existingTitle: null));

        var alert = cut.Find(".oficio-duplicate-numero");
        alert.VisibleText().Should().Contain("common.unknownMunicipio")
            .And.Contain(OficioUploadPanel.AnotherOrderKey)
            .And.Contain("123/2026");
        alert.ShouldHaveIdBadgeFor(ExistingOrderId);
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void DuplicateNumero_NamesThatAreThemselvesGuids_AreNotShown()
    {
        var cut = UploadIntoConflict(Conflict(MunicipioId.ToString(), ExistingOrderId));

        var alert = cut.Find(".oficio-duplicate-numero");
        alert.VisibleText().Should().Contain("common.unknownMunicipio").And.Contain(OficioUploadPanel.AnotherOrderKey);
        alert.ShouldHaveIdBadgeFor(ExistingOrderId);
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void DuplicateNumero_ClickingTheBadge_CopiesTheHoldingOrdersWholeId()
    {
        var cut = UploadIntoConflict(Conflict("Salvador", "Ofício fevereiro"));

        cut.Find(".oficio-duplicate-numero .entity-id-badge").Click();

        _clipboard.Copied.Should().Equal(ExistingOrderId);
    }

    [Fact]
    public void DuplicateNumero_SupersedeAndRetry_SupersedesTheHoldingOrder_AndRetriesTheUpload()
    {
        var conflict = Conflict("Salvador", "Ofício fevereiro");
        var uploads = 0;
        var superseded = new List<string>();
        _client.Upload = _ => ++uploads == 1 ? throw conflict : 7;
        _client.Supersede = superseded.Add;
        var cut = Render<OficioUploadPanel>(p => p.Add(c => c.OrderId, OrderId));
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("planilha", "oficio.xlsx"));
        cut.WaitForAssertion(() => cut.Find(".oficio-duplicate-numero").Should().NotBeNull());

        cut.Find(".form-actions .btn-secondary").Click();

        cut.WaitForAssertion(() => cut.FindAll(".oficio-duplicate-numero").Should().BeEmpty());
        superseded.Should().Equal(ExistingOrderId);
        cut.VisibleText().Should().Contain("admin.ipBilling.oficios.uploadSuccess[7]");
        cut.ShouldShowNoRawGuid();
    }

    /// <summary>
    /// A supersede the server refuses keeps the conflict alert (and its retry) on screen and never shows the server's
    /// GUID. Its sanitized message is not rendered at all while the conflict is shown — the generic error sits in the
    /// alert's <c>else</c> branch (pre-XD01-686 behaviour, reported, not asserted here).
    /// </summary>
    [Fact]
    public void DuplicateNumero_ASupersedeThatFails_KeepsTheConflict_AndShowsNoRawGuid()
    {
        _client.Supersede = _ => throw new KeyNotFoundException($"ServiceOrder '{ExistingOrderId}' was not found.");
        var cut = UploadIntoConflict(Conflict("Salvador", "Ofício fevereiro"));

        cut.Find(".form-actions .btn-secondary").Click();

        cut.WaitForAssertion(() => cut.Find(".form-actions .btn-secondary").HasAttribute("disabled").Should().BeFalse());
        cut.Find(".oficio-duplicate-numero").ShouldHaveIdBadgeFor(ExistingOrderId);
        cut.Find(".oficio-supersede-error").TextContent.Should().Contain(IpBillingErrorText.NotFoundKey);
        cut.VisibleText().Should().NotContain("was not found");
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void RowErrors_NamingGuids_AreShortened()
    {
        _client.Upload = _ => throw new OficioUploadRejectedException(
            "Planilha inválida.", [new OficioUploadRowError(3, "CodigoInstalacao", $"Installation already on order {ExistingOrderId}.")]);
        var cut = Render<OficioUploadPanel>(p => p.Add(c => c.OrderId, OrderId));

        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("planilha", "oficio.xlsx"));

        cut.WaitForAssertion(() => cut.Find("tbody").VisibleText().Should().Contain("#" + ExistingOrderId[..8]));
        cut.ShouldShowNoRawGuid();
    }

    // ── OficioDetail header ──────────────────────────────────────────────────

    private static ServiceOrder Order(string status) => new() { Id = OrderId, Title = "Ofício março", OrderTypeId = "ip-oficio", Status = status };

    private static OficioCalculationResult Calculated(string? numero) =>
        new(OrderId, IpBillingWorkflowGraph.Calculado, MunicipioId, "2026-03", numero, 10, 2, [], []);

    [Fact]
    public void Header_CarriesTheOrdersTitle_AndItsIdAsABadge()
    {
        var cut = Render<OficioDetail>(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado)));

        var header = cut.Find(".section-header-row h5");
        header.VisibleText().Should().Contain("Ofício março");
        header.ShouldHaveIdBadgeFor(OrderId);
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void Header_AfterCalculate_ShowsTheNumeroPrefeitura_BesideTheTitleAndBadge()
    {
        _client.Calculate = _ => Calculated("123/2026");
        var cut = Render<OficioDetail>(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado)));

        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() => cut.Find(".section-header-row h5").VisibleText().Should().Contain("123/2026"));
        var header = cut.Find(".section-header-row h5");
        header.VisibleText().Should().Contain("Ofício março").And.Contain("admin.ipBilling.oficios.numeroPrefeitura");
        header.ShouldHaveIdBadgeFor(OrderId);
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void Header_WithoutANumero_ShowsNoNumeroLabel()
    {
        _client.Calculate = _ => Calculated(null);
        var cut = Render<OficioDetail>(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado)));

        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() => cut.VisibleText().Should().Contain("admin.ipBilling.oficios.totalAgregado"));
        cut.Find(".section-header-row h5").VisibleText().Should().NotContain("admin.ipBilling.oficios.numeroPrefeitura");
        cut.Find(".section-header-row h5").ShouldHaveIdBadgeFor(OrderId);
    }

    [Fact]
    public void Header_ClickingTheBadge_CopiesTheOrdersWholeId()
    {
        var cut = Render<OficioDetail>(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado)));

        cut.Find(".section-header-row h5 .entity-id-badge").Click();

        _clipboard.Copied.Should().Equal(OrderId);
    }
}
