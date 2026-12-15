using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.IpBilling.Fiscalizacao;
using GeoAssets.IpBilling.Levantamento;
using GeoAssets.IpBilling.Oficio;
using GeoAssets.IpBilling.UI.Components;
using GeoAssets.IpBilling.Workflow;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using GeoAssets.Shared.Tests.TestSupport;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.IpBilling;

/// <summary>
/// XD01-686: the IP-billing detail components (<see cref="FiscalizacaoDetail"/>, <see cref="LevantamentoDetail"/>,
/// <see cref="OficioDetail"/>) and upload panels (<see cref="FiscalizacaoUploadPanel"/>,
/// <see cref="LevantamentoUploadPanel"/>, <see cref="OficioUploadPanel"/>) never put a server message's raw GUID in their
/// error banner: a <see cref="KeyNotFoundException"/> (<c>ServiceOrder '{guid}' was not found.</c>) is the localized
/// not-found text, any other message is shown with each GUID shortened to <c>#xxxxxxxx</c>.
/// </summary>
public sealed class IpBillingErrorSanitizationTests : BunitContext
{
    private const string NotFoundKey = IpBillingErrorTextTests.NotFoundKey;
    private const string OrderId = "5f0c9d2e-8a41-4b7e-9c3d-1e2f3a4b5c6d";
    private const string OtherId = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";

    private const string NotFoundMessage = $"ServiceOrder '{OrderId}' was not found.";
    private const string LockedMessage = $"Order '{OrderId}' is locked by run {OtherId}.";

    private readonly IpBillingClientFakes.OficioClient _oficio = new();
    private readonly IpBillingClientFakes.FiscalizacaoClient _fiscalizacao = new();
    private readonly IpBillingClientFakes.LevantamentoClient _levantamento = new();

    public IpBillingErrorSanitizationTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddIdBadgeServices();
        Services.AddSingleton<IOficioRestClient>(_oficio);
        Services.AddSingleton<IFiscalizacaoRestClient>(_fiscalizacao);
        Services.AddSingleton<ILevantamentoRestClient>(_levantamento);
    }

    private static ServiceOrder Order(string status) => new() { Id = OrderId, Title = "Ofício março", OrderTypeId = "ip-oficio", Status = status };

    private static void ShouldShowShortened(string visible)
    {
        visible.Should().Contain("#" + OrderId[..8], "a GUID of the message is shown in its short form");
        visible.Should().Contain("#" + OtherId[..8], "every GUID of the message is shortened, not only the first");
        visible.Should().Contain("is locked by run", "the rest of the message is kept");
        VisibleTextAssertions.HasRawGuid(visible).Should().BeFalse();
    }

    // ── Detail components ────────────────────────────────────────────────────

    [Fact]
    public void OficioDetail_ANotFoundOrder_ShowsTheLocalizedNotFoundText_NotTheServersGuid()
    {
        _oficio.Validate = _ => throw new KeyNotFoundException(NotFoundMessage);

        var cut = Render<OficioDetail>(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Validado)));

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").TextContent.Should().Contain(NotFoundKey));
        cut.Find(".attribute-errors").TextContent.Should().NotContain("was not found");
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void OficioDetail_AnotherFailureNamingGuids_ShowsThemShortened()
    {
        _oficio.Calculate = _ => throw new InvalidOperationException(LockedMessage);
        var cut = Render<OficioDetail>(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado)));

        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").Should().NotBeNull());
        ShouldShowShortened(cut.Find(".attribute-errors").VisibleText());
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void FiscalizacaoDetail_ANotFoundOrder_ShowsTheLocalizedNotFoundText_NotTheServersGuid()
    {
        _fiscalizacao.Failure = new KeyNotFoundException(NotFoundMessage);

        var cut = Render<FiscalizacaoDetail>(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Validado)));

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").TextContent.Should().Contain(NotFoundKey));
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void FiscalizacaoDetail_ANotFoundOrderOnCalculate_ShowsTheLocalizedNotFoundText()
    {
        var cut = Render<FiscalizacaoDetail>(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado)));
        _fiscalizacao.Failure = new KeyNotFoundException(NotFoundMessage);

        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").TextContent.Should().Contain(NotFoundKey));
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void FiscalizacaoDetail_AnotherFailureNamingGuids_ShowsThemShortened()
    {
        var cut = Render<FiscalizacaoDetail>(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado)));
        _fiscalizacao.Failure = new InvalidOperationException(LockedMessage);

        cut.Find("button.btn-success").Click();

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").Should().NotBeNull());
        ShouldShowShortened(cut.Find(".attribute-errors").VisibleText());
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void LevantamentoDetail_ANotFoundOrderOnCalculate_ShowsTheLocalizedNotFoundText()
    {
        var cut = Render<LevantamentoDetail>(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado)));
        _levantamento.Failure = new KeyNotFoundException(NotFoundMessage);

        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").TextContent.Should().Contain(NotFoundKey));
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void LevantamentoDetail_AnotherFailureNamingGuids_ShowsThemShortened()
    {
        var cut = Render<LevantamentoDetail>(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado)));
        _levantamento.Failure = new InvalidOperationException(LockedMessage);

        cut.Find("button.btn-success").Click();

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").Should().NotBeNull());
        ShouldShowShortened(cut.Find(".attribute-errors").VisibleText());
        cut.ShouldShowNoRawGuid();
    }

    // ── Upload panels ────────────────────────────────────────────────────────

    private static void Upload<TPanel>(IRenderedComponent<TPanel> cut)
        where TPanel : class, IComponent =>
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("planilha", "planilha.xlsx"));

    [Fact]
    public void FiscalizacaoUploadPanel_ANotFoundOrder_ShowsTheLocalizedNotFoundText()
    {
        _fiscalizacao.Failure = new KeyNotFoundException(NotFoundMessage);
        var cut = Render<FiscalizacaoUploadPanel>(p => p.Add(c => c.OrderId, OrderId));

        Upload(cut);

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").TextContent.Should().Contain(NotFoundKey));
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void FiscalizacaoUploadPanel_AnotherFailureNamingGuids_ShowsThemShortened()
    {
        _fiscalizacao.Failure = new InvalidOperationException(LockedMessage);
        var cut = Render<FiscalizacaoUploadPanel>(p => p.Add(c => c.OrderId, OrderId));

        Upload(cut);

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").Should().NotBeNull());
        ShouldShowShortened(cut.Find(".attribute-errors").VisibleText());
    }

    [Fact]
    public void FiscalizacaoUploadPanel_ARejectedUploadsMessageNamingTheOrder_IsShortened()
    {
        _fiscalizacao.Failure = new FiscalizacaoUploadRejectedException(LockedMessage, []);
        var cut = Render<FiscalizacaoUploadPanel>(p => p.Add(c => c.OrderId, OrderId));

        Upload(cut);

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").Should().NotBeNull());
        ShouldShowShortened(cut.Find(".attribute-errors").VisibleText());
    }

    [Fact]
    public void LevantamentoUploadPanel_ANotFoundOrder_ShowsTheLocalizedNotFoundText()
    {
        _levantamento.Failure = new KeyNotFoundException(NotFoundMessage);
        var cut = Render<LevantamentoUploadPanel>(p => p.Add(c => c.OrderId, OrderId));

        Upload(cut);

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").TextContent.Should().Contain(NotFoundKey));
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void LevantamentoUploadPanel_AnotherFailureNamingGuids_ShowsThemShortened()
    {
        _levantamento.Failure = new InvalidOperationException(LockedMessage);
        var cut = Render<LevantamentoUploadPanel>(p => p.Add(c => c.OrderId, OrderId));

        Upload(cut);

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").Should().NotBeNull());
        ShouldShowShortened(cut.Find(".attribute-errors").VisibleText());
    }

    [Fact]
    public void LevantamentoUploadPanel_ARejectedUploadsMessageNamingTheOrder_IsShortened()
    {
        _levantamento.Failure = new LevantamentoUploadRejectedException(LockedMessage, []);
        var cut = Render<LevantamentoUploadPanel>(p => p.Add(c => c.OrderId, OrderId));

        Upload(cut);

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").Should().NotBeNull());
        ShouldShowShortened(cut.Find(".attribute-errors").VisibleText());
    }

    [Fact]
    public void OficioUploadPanel_ANotFoundOrder_ShowsTheLocalizedNotFoundText()
    {
        _oficio.Upload = _ => throw new KeyNotFoundException(NotFoundMessage);
        var cut = Render<OficioUploadPanel>(p => p.Add(c => c.OrderId, OrderId));

        Upload(cut);

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").TextContent.Should().Contain(NotFoundKey));
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void OficioUploadPanel_AnotherFailureNamingGuids_ShowsThemShortened()
    {
        _oficio.Upload = _ => throw new InvalidOperationException(LockedMessage);
        var cut = Render<OficioUploadPanel>(p => p.Add(c => c.OrderId, OrderId));

        Upload(cut);

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").Should().NotBeNull());
        ShouldShowShortened(cut.Find(".attribute-errors").VisibleText());
    }

    [Fact]
    public void OficioUploadPanel_ARejectedUploadsMessageNamingTheOrder_IsShortened()
    {
        _oficio.Upload = _ => throw new OficioUploadRejectedException(LockedMessage, []);
        var cut = Render<OficioUploadPanel>(p => p.Add(c => c.OrderId, OrderId));

        Upload(cut);

        cut.WaitForAssertion(() => cut.Find(".attribute-errors").Should().NotBeNull());
        ShouldShowShortened(cut.Find(".attribute-errors").VisibleText());
    }
}
