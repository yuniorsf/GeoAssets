using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.IpBilling.Models;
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
/// XD01-689: <see cref="OficioDetail"/> reads the stored Ofício header when an order is shown, so its header carries the
/// Prefeitura's número on open — no Calculate needed — re-reads it after an upload, and never turns a failed or empty
/// read into an error banner.
/// </summary>
public sealed class OficioDetailHeaderReadTests : BunitContext
{
    private const string OrderId = "5a6b7c8d-9e0f-4a1b-8c2d-3e4f5a6b7c8d";
    private const string OtherOrderId = "9e8d7c6b-5a4f-4e3d-8c2b-1a0f9e8d7c6b";
    private const string NumeroKey = "admin.ipBilling.oficios.numeroPrefeitura";
    private static readonly Guid MunicipioId = new("1f2e3d4c-5b6a-4978-8a9b-0c1d2e3f4a5b");

    private readonly IpBillingClientFakes.OficioClient _client = new();

    public OficioDetailHeaderReadTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton<IOficioRestClient>(_client);
        Services.AddIdBadgeServices();
    }

    private static ServiceOrder Order(string status, string id = OrderId, string title = "Ofício março") =>
        new() { Id = id, Title = title, OrderTypeId = IpBillingOrderTypes.OficioId, Status = status };

    private static OficioHeaderView Stored(string? numero, string orderId = OrderId, bool validated = false) =>
        new(orderId, MunicipioId, "2026-03", numero, validated);

    private static OficioCalculationResult Calculated(string? numero) =>
        new(OrderId, IpBillingWorkflowGraph.Calculado, MunicipioId, "2026-03", numero, 10, 2, [], []);

    private static OficioValidationResult Posted() =>
        new(OrderId, IpBillingWorkflowGraph.Validado, 8, 7,
            new Faturamento { MunicipioId = MunicipioId, Competencia = "2026-03", KwhFaturado = 236.5m },
            DeltaKwh: 12.5m, ExactPoints: 4);

    private IRenderedComponent<OficioDetail> Show(IServiceOrder order) =>
        Render<OficioDetail>(p => p.Add(c => c.Order, order));

    [Theory]
    [InlineData(IpBillingWorkflowGraph.Carregado)]
    [InlineData(IpBillingWorkflowGraph.Calculado)]
    [InlineData(IpBillingWorkflowGraph.Validado)]
    public void OnOpen_ShowsTheStoredNumero_WithoutCalculating(string status)
    {
        _client.Header = _ => Stored("123/2026", validated: string.Equals(status, IpBillingWorkflowGraph.Validado, StringComparison.Ordinal));
        _client.Validate = _ => Posted();

        var cut = Show(Order(status));

        cut.WaitForAssertion(() => cut.Find(".oficio-detail-numero").VisibleText().Should().Contain("123/2026"));
        cut.Find(".oficio-detail-numero").VisibleText().Should().Contain(NumeroKey);
        cut.Find(".section-header-row h5").ShouldHaveIdBadgeFor(OrderId);
        _client.HeaderReads.Should().Equal(OrderId);
        _client.Calculations.Should().BeEmpty("the número is read from the stored header, not by calculating");
        cut.FindAll(".attribute-errors").Should().BeEmpty();
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void OnOpen_TheNumeroIsTrimmed()
    {
        _client.Header = _ => Stored("  123/2026  ");

        var cut = Show(Order(IpBillingWorkflowGraph.Calculado));

        cut.WaitForAssertion(() => cut.Find(".oficio-detail-numero").TextContent.Should().EndWith(": 123/2026"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void OnOpen_AHeaderWithoutANumero_ShowsNoNumero_AndNoErrorBanner(string? numero)
    {
        _client.Header = _ => Stored(numero);

        var cut = Show(Order(IpBillingWorkflowGraph.Calculado));

        cut.WaitForAssertion(() => _client.HeaderReads.Should().Equal(OrderId));
        cut.FindAll(".oficio-detail-numero").Should().BeEmpty();
        cut.FindAll(".attribute-errors").Should().BeEmpty();
        cut.Find(".section-header-row h5").VisibleText().Should().Contain("Ofício março");
    }

    [Fact]
    public void OnOpen_NoStoredHeader_ShowsNoNumero_AndNoErrorBanner()
    {
        _client.Header = _ => null;

        var cut = Show(Order(IpBillingWorkflowGraph.Carregado));

        cut.WaitForAssertion(() => _client.HeaderReads.Should().Equal(OrderId));
        cut.FindAll(".oficio-detail-numero").Should().BeEmpty();
        cut.FindAll(".attribute-errors").Should().BeEmpty();
        cut.FindComponents<OficioUploadPanel>().Should().ContainSingle("the rest of the detail renders as before");
    }

    [Fact]
    public void OnOpen_AFailedHeaderRead_ShowsNoNumero_AndNoErrorBanner()
    {
        _client.Header = _ => throw new HttpRequestException($"GET oficio/{OrderId}/header answered 500.");

        var cut = Show(Order(IpBillingWorkflowGraph.Calculado));

        cut.WaitForAssertion(() => _client.HeaderReads.Should().Equal(OrderId));
        cut.FindAll(".oficio-detail-numero").Should().BeEmpty();
        cut.FindAll(".attribute-errors").Should().BeEmpty("the header read is best effort");
        cut.VisibleText().Should().NotContain("answered 500");
        cut.FindAll("button.btn-primary").Should().ContainSingle("Calculate is still offered");
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void OnOpen_AValidadoOrder_StillShowsItsPosting_AfterAFailedHeaderRead()
    {
        _client.Header = _ => throw new HttpRequestException("boom");
        _client.Validate = _ => Posted();

        var cut = Show(Order(IpBillingWorkflowGraph.Validado));

        cut.WaitForAssertion(() => cut.FindComponents<InspectionPostingSummary>().Should().ContainSingle());
        cut.VisibleText().Should().Contain("admin.ipBilling.inspectionPosting.postedKwh")
            .And.Contain("admin.ipBilling.oficios.totalAgregado");
        cut.FindAll(".oficio-detail-numero").Should().BeEmpty();
        cut.FindAll(".attribute-errors").Should().BeEmpty();
        _client.Calculations.Should().BeEmpty();
    }

    [Fact]
    public void OnOpen_AValidadoOrder_ShowsBothItsNumeroAndItsPosting()
    {
        _client.Header = _ => Stored("123/2026", validated: true);
        _client.Validate = _ => Posted();

        var cut = Show(Order(IpBillingWorkflowGraph.Validado));

        cut.WaitForAssertion(() => cut.FindComponents<InspectionPostingSummary>().Should().ContainSingle());
        cut.Find(".oficio-detail-numero").VisibleText().Should().Contain("123/2026");
    }

    [Fact]
    public void OnOpen_ANumeroHoldingAGuid_ShowsItShortened()
    {
        _client.Header = _ => Stored($"OF {OtherOrderId}");

        var cut = Show(Order(IpBillingWorkflowGraph.Calculado));

        cut.WaitForAssertion(() => cut.Find(".oficio-detail-numero").VisibleText().Should().Contain("#" + OtherOrderId[..8]));
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void AfterAnUpload_TheHeaderIsReadAgain_AndShowsTheNewNumero()
    {
        var uploaded = false;
        _client.Header = _ => uploaded ? Stored("456/2026") : null;
        _client.Upload = _ =>
        {
            uploaded = true;
            return 3;
        };
        var cut = Show(Order(IpBillingWorkflowGraph.Carregado));
        cut.WaitForAssertion(() => _client.HeaderReads.Should().Equal(OrderId));
        cut.FindAll(".oficio-detail-numero").Should().BeEmpty();

        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("planilha", "oficio.xlsx"));

        cut.WaitForAssertion(() => cut.Find(".oficio-detail-numero").VisibleText().Should().Contain("456/2026"));
        _client.HeaderReads.Should().Equal(OrderId, OrderId);
        _client.Calculations.Should().BeEmpty();
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void Calculate_StillUpdatesTheNumero_FromItsResult()
    {
        _client.Header = _ => Stored("111/2026");
        _client.Calculate = _ => Calculated("222/2026");
        var cut = Show(Order(IpBillingWorkflowGraph.Calculado));
        cut.WaitForAssertion(() => cut.Find(".oficio-detail-numero").VisibleText().Should().Contain("111/2026"));

        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() => cut.Find(".oficio-detail-numero").VisibleText().Should().Contain("222/2026"));
        cut.Find(".oficio-detail-numero").VisibleText().Should().NotContain("111/2026");
        _client.Calculations.Should().Equal(OrderId);
        _client.HeaderReads.Should().Equal(OrderId);
    }

    [Fact]
    public void SwitchingToAnotherOrder_ReadsThatOrdersHeader()
    {
        _client.Header = id => string.Equals(id, OrderId, StringComparison.Ordinal) ? Stored("111/2026") : Stored("222/2026", OtherOrderId);
        var cut = Show(Order(IpBillingWorkflowGraph.Calculado));
        cut.WaitForAssertion(() => cut.Find(".oficio-detail-numero").VisibleText().Should().Contain("111/2026"));

        cut.Render(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado, OtherOrderId, "Ofício abril")));

        cut.WaitForAssertion(() => cut.Find(".oficio-detail-numero").VisibleText().Should().Contain("222/2026"));
        cut.Find(".section-header-row h5").VisibleText().Should().Contain("Ofício abril").And.NotContain("111/2026");
        cut.Find(".section-header-row h5").ShouldHaveIdBadgeFor(OtherOrderId);
        _client.HeaderReads.Should().Equal(OrderId, OtherOrderId);
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void SwitchingToAnOrderWithoutAHeader_ClearsThePreviousNumero()
    {
        _client.Header = id => string.Equals(id, OrderId, StringComparison.Ordinal) ? Stored("111/2026") : null;
        var cut = Show(Order(IpBillingWorkflowGraph.Calculado));
        cut.WaitForAssertion(() => cut.Find(".oficio-detail-numero").VisibleText().Should().Contain("111/2026"));

        cut.Render(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado, OtherOrderId, "Ofício abril")));

        cut.WaitForAssertion(() => _client.HeaderReads.Should().Equal(OrderId, OtherOrderId));
        cut.FindAll(".oficio-detail-numero").Should().BeEmpty();
    }

    [Fact]
    public void ReRenderingTheSameOrder_DoesNotReadItsHeaderAgain()
    {
        _client.Header = _ => Stored("111/2026");
        var cut = Show(Order(IpBillingWorkflowGraph.Calculado));
        cut.WaitForAssertion(() => cut.Find(".oficio-detail-numero").Should().NotBeNull());

        cut.Render(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado)));

        _client.HeaderReads.Should().Equal(OrderId);
    }

    [Fact]
    public void AnAnswerForAnOrderNoLongerShown_IsIgnored()
    {
        var first = new TaskCompletionSource<OficioHeaderView?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.PendingHeader = id => string.Equals(id, OrderId, StringComparison.Ordinal)
            ? first.Task
            : Task.FromResult<OficioHeaderView?>(Stored("222/2026", OtherOrderId));
        var cut = Show(Order(IpBillingWorkflowGraph.Calculado));

        cut.Render(p => p.Add(c => c.Order, Order(IpBillingWorkflowGraph.Calculado, OtherOrderId, "Ofício abril")));
        cut.WaitForAssertion(() => cut.Find(".oficio-detail-numero").VisibleText().Should().Contain("222/2026"));
        var renders = cut.RenderCount;

        first.SetResult(Stored("111/2026"));

        cut.WaitForState(() => cut.RenderCount > renders); // the first order's OnParametersSetAsync finished and re-rendered
        cut.Find(".oficio-detail-numero").VisibleText().Should().Contain("222/2026").And.NotContain("111/2026");
        _client.HeaderReads.Should().Equal(OrderId, OtherOrderId);
    }
}
