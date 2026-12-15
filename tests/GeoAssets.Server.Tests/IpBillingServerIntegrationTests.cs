using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.IpBilling.AssetTypes;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.FaturamentoLedger;
using GeoAssets.IpBilling.Fiscalizacao;
using GeoAssets.IpBilling.Levantamento;
using GeoAssets.IpBilling.Oficio;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Repositories;
using GeoAssets.IpBilling.Resolution;
using GeoAssets.IpBilling.Server;
using GeoAssets.IpBilling.Workflow;
using GeoAssets.Provider.Xlsx;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.Rest;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace GeoAssets.Server.Tests;

public sealed class IpBillingServerIntegrationTests
{
    [Fact]
    public async Task GetPolesForTransformer_ResolvesIndexLocallyAndQueriesCoreServerOverHttp()
    {
        var (provider, transformerId, pole1Id, pole2Id) = SeedTestNetwork();

        using var coreServer = await BuildCoreServerAsync(provider);
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");

        var transformerResolver = new StubTransformerResolver(
            new Dictionary<(string, string), Guid>
            {
                [("3550308", "INST-001")] = transformerId,
            });

        using var ipBillingServer = await BuildIpBillingServerAsync(coreHttpClient, transformerResolver);
        using var ipBillingClient = ipBillingServer.CreateClient();

        var okResponse = await ipBillingClient.GetAsync(
            new Uri("/api/ip-billing/transformers/3550308/INST-001/poles", UriKind.Relative));
        okResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var poles = await okResponse.Content.ReadFromJsonAsync<List<Guid>>();
        poles.Should().NotBeNull();
        poles.Should().BeEquivalentTo([pole1Id, pole2Id]);

        var missingResponse = await ipBillingClient.GetAsync(
            new Uri("/api/ip-billing/transformers/3550308/UNKNOWN/poles", UriKind.Relative));
        missingResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CalculateAndValidateOrders_QueriesCoreServerAndPostsSetAndAccumulateIdempotently()
    {
        var (provider, transformerId, _, _) = SeedTestNetwork();

        using var coreServer = await BuildCoreServerAsync(provider);
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");

        var transformerResolver = new StubTransformerResolver(
            new Dictionary<(string, string), Guid>
            {
                [("3550308", "INST-001")] = transformerId,
            });

        using var ipBillingServer = await BuildIpBillingServerAsync(coreHttpClient, transformerResolver);
        using var ipBillingClient = ipBillingServer.CreateClient();

        var levVal = await RunOrderCalculationAndValidationAsync(
            ipBillingClient,
            IpBillingOrderTypes.LevantamentoId,
            quantity: 10);

        levVal.Status.Should().Be(IpBillingWorkflowGraph.Validado);
        levVal.PostingMode.Should().Be(FaturamentoPostingMode.Set);
        var baselineKwh = levVal.Faturamento.KwhFaturado;
        baselineKwh.Should().BeGreaterThan(0m);

        var fiscVal = await RunOrderCalculationAndValidationAsync(
            ipBillingClient,
            IpBillingOrderTypes.FiscalizacaoId,
            quantity: 2);

        fiscVal.PostingMode.Should().Be(FaturamentoPostingMode.Accumulate);
        fiscVal.Faturamento.KwhFaturado.Should().BeGreaterThan(baselineKwh);

        var idempotentRetry = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/orders/{fiscVal.OrderId}/validate", UriKind.Relative),
            new IpBillingRestApiExtensions.ValidateOrderRequest("auditor"));
        idempotentRetry.EnsureSuccessStatusCode();
        var retryBody = await idempotentRetry.Content.ReadFromJsonAsync<IpBillingValidationResult>();
        retryBody!.Faturamento.KwhFaturado.Should().Be(fiscVal.Faturamento.KwhFaturado);
    }

    [Fact]
    public async Task LevantamentoUploadCalculateValidate_HappyPath_SetsLedgerBaselineAndMemoriaCalculo()
    {
        var (provider, transformerId, _, _) = SeedTestNetwork();

        using var coreServer = await BuildCoreServerAsync(provider);
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");

        var transformerResolver = new StubTransformerResolver(
            new Dictionary<(string, string), Guid> { [("3550308", "INST-001")] = transformerId });

        var rawRows = new List<IReadOnlyList<string?>>
        {
            new string?[] { "Código de Instalação", "Tipo de Lâmpada", "Potência (W)", "Quantidade" },
            new string?[] { "INST-001", "LD", "100", "10" },
        };

        using var ipBillingServer = await BuildIpBillingServerAsync(coreHttpClient, transformerResolver, new StubWorkbookReader(rawRows));
        using var ipBillingClient = ipBillingServer.CreateClient();

        var createResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/orders", UriKind.Relative),
            new IpBillingRestApiExtensions.CreateOrderRequest(IpBillingOrderTypes.LevantamentoId, "Levantamento", "3550308", "2026-03", null, "tester"));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var order = await createResp.Content.ReadFromJsonAsync<ServiceOrder>();

        using var uploadContent = new MultipartFormDataContent();
        uploadContent.Add(new ByteArrayContent([0x01, 0x02]), "file", "levantamento.xlsx");
        var uploadResp = await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/levantamento/{order!.Id}/upload", UriKind.Relative), uploadContent);
        uploadResp.EnsureSuccessStatusCode();

        var calcResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/levantamento/{order.Id}/calculate", UriKind.Relative),
            new IpBillingLevantamentoRestApiExtensions.LevantamentoCalculateRequest(new DateOnly(2026, 3, 31), "tester"));
        calcResp.EnsureSuccessStatusCode();
        var calcResult = await calcResp.Content.ReadFromJsonAsync<LevantamentoCalculationResult>();
        calcResult!.Status.Should().Be(IpBillingWorkflowGraph.Calculado);
        calcResult.TransformerLines.Should().ContainSingle();
        calcResult.UnresolvedCodigosInstalacao.Should().BeEmpty();
        calcResult.NormalKwh.Should().BeGreaterThan(0m);

        // Re-running Calculate while already Calculado is a same-status no-op recompute.
        var recalcResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/levantamento/{order.Id}/calculate", UriKind.Relative),
            new IpBillingLevantamentoRestApiExtensions.LevantamentoCalculateRequest(new DateOnly(2026, 3, 31), "tester"));
        recalcResp.EnsureSuccessStatusCode();

        var valResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/levantamento/{order.Id}/validate", UriKind.Relative),
            new IpBillingLevantamentoRestApiExtensions.LevantamentoValidateRequest("auditor"));
        valResp.EnsureSuccessStatusCode();
        var valResult = await valResp.Content.ReadFromJsonAsync<LevantamentoValidationResult>();
        valResult!.Status.Should().Be(IpBillingWorkflowGraph.Validado);
        valResult.Faturamento.KwhFaturado.Should().Be(calcResult.TotalCalculatedKwh);

        var memResp = await ipBillingClient.GetAsync(
            new Uri($"/api/ip-billing/levantamento/{order.Id}/memoria-calculo", UriKind.Relative));
        memResp.EnsureSuccessStatusCode();
        var mem = await memResp.Content.ReadFromJsonAsync<IpBillingLevantamentoRestApiExtensions.LevantamentoMemoriaCalculoResponse>();
        mem!.OrderStatus.Should().Be(IpBillingWorkflowGraph.Validado);
        mem.TotalCalculatedKwh.Should().Be(calcResult.TotalCalculatedKwh);
        mem.TransformerLines.Should().ContainSingle();
    }

    /// <summary>
    /// XD01-188's rollback/idempotency-safety acceptance criterion. <see cref="LevantamentoCalculationService.ValidateAsync"/>
    /// posts to the Faturamento ledger and <c>SaveChangesAsync</c>s FIRST, then transitions the
    /// ServiceOrder to Validado via a separate <c>AppendActionAsync</c> call afterward — a
    /// deliberate ordering (see <see cref="GeoAssets.IpBilling.FaturamentoLedger.FaturamentoLedgerService"/>'s
    /// doc comment for the full reasoning) that never leaves a "Validado with no posted money"
    /// state, at the cost of a transient window where the ledger is posted but the order hasn't
    /// caught up. This test forces a crash in exactly that window (inside the order-transition
    /// call, after the ledger write has already committed) and proves: (1) the ledger was
    /// genuinely posted despite the order failing to transition — the real, non-rolled-back
    /// state — and (2) retrying the same validate call is idempotency-safe: it does not
    /// double-post, and it completes the transition the second time.
    /// </summary>
    [Fact]
    public async Task LevantamentoValidate_CrashAfterLedgerWriteBeforeOrderTransition_IsSafeToRetry()
    {
        var (provider, transformerId, _, _) = SeedTestNetwork();

        using var coreServer = await BuildCoreServerAsync(provider);
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");

        var transformerResolver = new StubTransformerResolver(
            new Dictionary<(string, string), Guid> { [("3550308", "INST-001")] = transformerId });

        var rawRows = new List<IReadOnlyList<string?>>
        {
            new string?[] { "Código de Instalação", "Tipo de Lâmpada", "Potência (W)", "Quantidade" },
            new string?[] { "INST-001", "LD", "100", "10" },
        };

        FaultInjectingOrderRepository? faultRepo = null;
        using var ipBillingServer = await BuildIpBillingServerAsync(
            coreHttpClient,
            transformerResolver,
            new StubWorkbookReader(rawRows),
            decorateOrderRepository: real =>
            {
                faultRepo = new FaultInjectingOrderRepository(real);
                return faultRepo;
            });
        using var ipBillingClient = ipBillingServer.CreateClient();

        var createResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/orders", UriKind.Relative),
            new IpBillingRestApiExtensions.CreateOrderRequest(IpBillingOrderTypes.LevantamentoId, "Levantamento", "3550308", "2026-03", null, "tester"));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var order = await createResp.Content.ReadFromJsonAsync<ServiceOrder>();

        using var uploadContent = new MultipartFormDataContent();
        uploadContent.Add(new ByteArrayContent([0x01, 0x02]), "file", "levantamento.xlsx");
        (await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/levantamento/{order!.Id}/upload", UriKind.Relative), uploadContent))
            .EnsureSuccessStatusCode();

        var calcResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/levantamento/{order.Id}/calculate", UriKind.Relative),
            new IpBillingLevantamentoRestApiExtensions.LevantamentoCalculateRequest(new DateOnly(2026, 3, 31), "tester"));
        calcResp.EnsureSuccessStatusCode();
        var calcResult = await calcResp.Content.ReadFromJsonAsync<LevantamentoCalculationResult>();

        // Arm the fault, then validate — the ledger write happens, then the order-transition
        // call throws an InvalidOperationException, which the endpoint's own catch block
        // (apps/GeoAssets.IpBilling.Server/IpBillingLevantamentoRestApiExtensions.cs) converts
        // to a 400 rather than letting it surface as an unhandled 500 — either way, the point
        // is the ledger write already committed by the time this failure happens.
        faultRepo!.FaultArmed = true;
        var failedValResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/levantamento/{order.Id}/validate", UriKind.Relative),
            new IpBillingLevantamentoRestApiExtensions.LevantamentoValidateRequest("auditor"));
        failedValResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // The real, non-rolled-back state: the ledger WAS posted even though the order never
        // transitioned to Validado (still Calculado) — proving this is genuinely NOT a two-phase
        // rollback, exactly as documented.
        var orderAfterCrash = await ipBillingClient.GetAsync(new Uri($"/api/ip-billing/orders/{order.Id}", UriKind.Relative));
        orderAfterCrash.EnsureSuccessStatusCode();
        var orderStateAfterCrash = await orderAfterCrash.Content.ReadFromJsonAsync<ServiceOrder>();
        orderStateAfterCrash!.Status.Should().Be(IpBillingWorkflowGraph.Calculado,
            "the fault threw inside the order-transition call, after the ledger write had already committed");

        // Disarm the fault and retry the identical validate call — idempotency-safe: no
        // double-post, and the transition now completes.
        faultRepo.FaultArmed = false;
        var retryValResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/levantamento/{order.Id}/validate", UriKind.Relative),
            new IpBillingLevantamentoRestApiExtensions.LevantamentoValidateRequest("auditor"));
        retryValResp.EnsureSuccessStatusCode();
        var retryResult = await retryValResp.Content.ReadFromJsonAsync<LevantamentoValidationResult>();
        retryResult!.Status.Should().Be(IpBillingWorkflowGraph.Validado);
        retryResult.Faturamento.KwhFaturado.Should().Be(calcResult!.TotalCalculatedKwh,
            "the retry must not double-post the already-committed ledger entry");
    }

    [Fact]
    // XD01-188 found that Fiscalização validation did not post to the ledger (no point-to-kWh
    // conversion rule existed). XD01-301 added that rule, so this legacy 3-column sheet — no
    // lamp columns — now also posts, provisionally, at the chart's mean watts-per-point.
    public async Task FiscalizacaoUploadCalculateValidate_HappyPath_ComputesAgregadoAndRetroativo()
    {
        using var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");

        var rawRows = new List<IReadOnlyList<string?>>
        {
            new string?[] { "Código de Instalação", "Grupo de Operação", "Quantidade" },
            new string?[] { "INST-001", "1", "10" },
            new string?[] { "INST-001", "2", "3" },
            new string?[] { "INST-001", "3", "2" },
            new string?[] { "INST-001", "4", "1" },
        };

        using var ipBillingServer = await BuildIpBillingServerAsync(
            coreHttpClient, new StubTransformerResolver(new Dictionary<(string, string), Guid>()), new StubWorkbookReader(rawRows));
        using var ipBillingClient = ipBillingServer.CreateClient();

        var createResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/orders", UriKind.Relative),
            new IpBillingRestApiExtensions.CreateOrderRequest(IpBillingOrderTypes.FiscalizacaoId, "Fiscalização", "3550308", "2026-03", null, "tester"));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var order = await createResp.Content.ReadFromJsonAsync<ServiceOrder>();

        using var uploadContent = new MultipartFormDataContent();
        uploadContent.Add(new ByteArrayContent([0x01, 0x02]), "file", "fiscalizacao.xlsx");
        var uploadResp = await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/fiscalizacao/{order!.Id}/upload", UriKind.Relative), uploadContent);
        uploadResp.EnsureSuccessStatusCode();

        var calcResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/fiscalizacao/{order.Id}/calculate", UriKind.Relative),
            new IpBillingFiscalizacaoRestApiExtensions.FiscalizacaoCalculateRequest("tester"));
        calcResp.EnsureSuccessStatusCode();
        var calcResult = await calcResp.Content.ReadFromJsonAsync<FiscalizacaoCalculationResult>();
        calcResult!.Status.Should().Be(IpBillingWorkflowGraph.Calculado);
        calcResult.Lines.Should().ContainSingle();
        // Agregado = 10 - 3 + 2 - 1 = 8; Retroativo = 10 - 3 = 7 (ops 3/4 excluded).
        calcResult.TotalAgregado.Should().Be(8);
        calcResult.TotalRetroativo.Should().Be(7);

        var valResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/fiscalizacao/{order.Id}/validate", UriKind.Relative),
            new IpBillingFiscalizacaoRestApiExtensions.FiscalizacaoValidateRequest("auditor"));
        valResp.EnsureSuccessStatusCode();
        var valResult = await valResp.Content.ReadFromJsonAsync<FiscalizacaoValidationResult>();
        valResult!.Status.Should().Be(IpBillingWorkflowGraph.Validado);
        valResult.TotalAgregado.Should().Be(8);
        valResult.TotalRetroativo.Should().Be(7);
        AssertLegacySheetPostedProvisionally(
            valResult.Faturamento, valResult.DeltaKwh, valResult.IsProvisional, valResult.ExactPoints, valResult.ProvisionalPoints);
    }

    [Fact]
    public async Task FiscalizacaoUpload_MalformedRows_RejectedWithStructuredRowErrors()
    {
        using var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");

        var rawRows = new List<IReadOnlyList<string?>>
        {
            new string?[] { "Código de Instalação", "Grupo de Operação", "Quantidade" },
            new string?[] { "INST-001", "9", "10" },  // unrecognized operation group
            new string?[] { null, "1", "10" },        // missing código
        };

        using var ipBillingServer = await BuildIpBillingServerAsync(
            coreHttpClient, new StubTransformerResolver(new Dictionary<(string, string), Guid>()), new StubWorkbookReader(rawRows));
        using var ipBillingClient = ipBillingServer.CreateClient();

        var createResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/orders", UriKind.Relative),
            new IpBillingRestApiExtensions.CreateOrderRequest(IpBillingOrderTypes.FiscalizacaoId, "Fiscalização", "3550308", "2026-03", null, "tester"));
        var order = await createResp.Content.ReadFromJsonAsync<ServiceOrder>();

        using var uploadContent = new MultipartFormDataContent();
        uploadContent.Add(new ByteArrayContent([0x01]), "file", "fiscalizacao.xlsx");
        var uploadResp = await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/fiscalizacao/{order!.Id}/upload", UriKind.Relative), uploadContent);

        uploadResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await uploadResp.Content.ReadAsStringAsync();
        body.Should().Contain("Grupo de Operação");
        body.Should().Contain("Código de Instalação");
    }

    [Fact]
    public async Task OficioUploadCalculateValidate_HappyPath_ComputesAgregadoAndRetroativo()
    {
        using var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");

        var rawRows = new List<IReadOnlyList<string?>>
        {
            new string?[] { "Código de Instalação", "Grupo de Operação", "Quantidade" },
            new string?[] { "INST-001", "1", "10" },
            new string?[] { "INST-001", "2", "3" },
            new string?[] { "INST-001", "3", "2" },
            new string?[] { "INST-001", "4", "1" },
        };

        using var ipBillingServer = await BuildIpBillingServerAsync(
            coreHttpClient, new StubTransformerResolver(new Dictionary<(string, string), Guid>()), new StubWorkbookReader(rawRows));
        using var ipBillingClient = ipBillingServer.CreateClient();

        var createResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/orders", UriKind.Relative),
            new IpBillingRestApiExtensions.CreateOrderRequest(IpBillingOrderTypes.OficioId, "Ofício", "3550308", "2026-03", null, "tester"));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var order = await createResp.Content.ReadFromJsonAsync<ServiceOrder>();

        using var uploadContent = new MultipartFormDataContent();
        uploadContent.Add(new ByteArrayContent([0x01, 0x02]), "file", "oficio.xlsx");
        var uploadResp = await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/oficio/{order!.Id}/upload?numeroPrefeitura=OF-2026-001", UriKind.Relative), uploadContent);
        uploadResp.EnsureSuccessStatusCode();

        var calcResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/oficio/{order.Id}/calculate", UriKind.Relative),
            new IpBillingOficioRestApiExtensions.OficioCalculateRequest("tester"));
        calcResp.EnsureSuccessStatusCode();
        var calcResult = await calcResp.Content.ReadFromJsonAsync<OficioCalculationResult>();
        calcResult!.Status.Should().Be(IpBillingWorkflowGraph.Calculado);
        calcResult.NumeroPrefeitura.Should().Be("OF-2026-001");
        calcResult.Lines.Should().ContainSingle();
        // Agregado = 10 - 3 + 2 - 1 = 8 (same formula as Fiscalização).
        calcResult.TotalAgregado.Should().Be(8);
        // Retroativo under the default symmetric policy = 10 - 3 + 2 - 1 = 8 (flagged business-rule ambiguity, see XD01-185).
        calcResult.TotalRetroativo.Should().Be(8);
        calcResult.Swaps.Should().ContainSingle(s => s.CodigoInstalacao == "INST-001" && s.IsSwap);

        var valResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/oficio/{order.Id}/validate", UriKind.Relative),
            new IpBillingOficioRestApiExtensions.OficioValidateRequest("auditor"));
        valResp.EnsureSuccessStatusCode();
        var valResult = await valResp.Content.ReadFromJsonAsync<OficioValidationResult>();
        valResult!.Status.Should().Be(IpBillingWorkflowGraph.Validado);
        valResult.TotalAgregado.Should().Be(8);
        valResult.TotalRetroativo.Should().Be(8);
        AssertLegacySheetPostedProvisionally(
            valResult.Faturamento, valResult.DeltaKwh, valResult.IsProvisional, valResult.ExactPoints, valResult.ProvisionalPoints);
    }

    [Fact]
    public async Task OficioUpload_DuplicateNumero_RejectedUntilSuperseded()
    {
        using var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");

        var rawRows = new List<IReadOnlyList<string?>>
        {
            new string?[] { "Código de Instalação", "Grupo de Operação", "Quantidade" },
            new string?[] { "INST-001", "1", "5" },
        };

        using var ipBillingServer = await BuildIpBillingServerAsync(
            coreHttpClient, new StubTransformerResolver(new Dictionary<(string, string), Guid>()), new StubWorkbookReader(rawRows));
        using var ipBillingClient = ipBillingServer.CreateClient();

        async Task<ServiceOrder> CreateOrderAsync()
        {
            var resp = await ipBillingClient.PostAsJsonAsync(
                new Uri("/api/ip-billing/orders", UriKind.Relative),
                new IpBillingRestApiExtensions.CreateOrderRequest(IpBillingOrderTypes.OficioId, "Ofício", "3550308", "2026-03", null, "tester"));
            return (await resp.Content.ReadFromJsonAsync<ServiceOrder>())!;
        }

        var order1 = await CreateOrderAsync();
        using var upload1 = new MultipartFormDataContent { { new ByteArrayContent([0x01]), "file", "oficio1.xlsx" } };
        var upload1Resp = await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/oficio/{order1.Id}/upload?numeroPrefeitura=OF-2026-002", UriKind.Relative), upload1);
        upload1Resp.EnsureSuccessStatusCode();

        var order2 = await CreateOrderAsync();
        using var upload2 = new MultipartFormDataContent { { new ByteArrayContent([0x01]), "file", "oficio2.xlsx" } };
        var upload2Resp = await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/oficio/{order2.Id}/upload?numeroPrefeitura=OF-2026-002", UriKind.Relative), upload2);
        upload2Resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflictBody = await upload2Resp.Content.ReadFromJsonAsync<IpBillingOficioRestApiExtensions.DuplicateNumeroResponse>();
        conflictBody!.NumeroPrefeitura.Should().Be("OF-2026-002");
        conflictBody.ExistingServiceOrderId.Should().Be(order1.Id);

        var supersedeResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/oficio/{order1.Id}/supersede", UriKind.Relative),
            new IpBillingOficioRestApiExtensions.OficioSupersedeRequest("auditor"));
        supersedeResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var upload2Retry = new MultipartFormDataContent { { new ByteArrayContent([0x01]), "file", "oficio2.xlsx" } };
        var upload2RetryResp = await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/oficio/{order2.Id}/upload?numeroPrefeitura=OF-2026-002", UriKind.Relative), upload2Retry);
        upload2RetryResp.EnsureSuccessStatusCode();
    }

    // ── XD01-689: GET /oficio/{orderId}/header ───────────────────────────────

    private static readonly IReadOnlyList<IReadOnlyList<string?>> OneOficioRow =
    [
        new string?[] { "Código de Instalação", "Grupo de Operação", "Quantidade" },
        new string?[] { "INST-001", "1", "5" },
    ];

    private sealed class OficioHeaderHost : IDisposable
    {
        private readonly TestServer _server;
        private readonly TestServer _coreServer;
        private readonly HttpClient _coreHttpClient;

        public OficioHeaderHost(TestServer server, TestServer coreServer, HttpClient coreHttpClient, InspectionFakes inspection)
        {
            _server = server;
            _coreServer = coreServer;
            _coreHttpClient = coreHttpClient;
            Inspection = inspection;
            Client = server.CreateClient();
            Orders = (HidingOrderRepository)server.Services.GetRequiredService<IServiceOrderRepository>();
        }

        public HttpClient Client { get; }

        public InspectionFakes Inspection { get; }

        /// <summary>The host's order repository: forwards to the in-memory one, hiding <see cref="HidingOrderRepository.Hidden"/>.</summary>
        public HidingOrderRepository Orders { get; }

        public async Task<ServiceOrder> CreateOficioAsync()
        {
            var response = await Client.PostAsJsonAsync(
                new Uri("/api/ip-billing/orders", UriKind.Relative),
                new IpBillingRestApiExtensions.CreateOrderRequest(IpBillingOrderTypes.OficioId, "Ofício", "3550308", "2026-03", null, "tester"));
            response.StatusCode.Should().Be(HttpStatusCode.Created);
            return (await response.Content.ReadFromJsonAsync<ServiceOrder>())!;
        }

        public async Task UploadAsync(string orderId, string numero)
        {
            using var content = new MultipartFormDataContent { { new ByteArrayContent([0x01]), "file", "oficio.xlsx" } };
            var response = await Client.PostAsync(
                new Uri($"/api/ip-billing/oficio/{orderId}/upload?numeroPrefeitura={Uri.EscapeDataString(numero)}", UriKind.Relative), content);
            response.EnsureSuccessStatusCode();
        }

        public Task<HttpResponseMessage> GetHeaderAsync(string orderId) =>
            Client.GetAsync(new Uri($"/api/ip-billing/oficio/{Uri.EscapeDataString(orderId)}/header", UriKind.Relative));

        public void Dispose()
        {
            Client.Dispose();
            _server.Dispose();
            _coreHttpClient.Dispose();
            _coreServer.Dispose();
        }
    }

    private static async Task<OficioHeaderHost> BuildOficioHeaderHostAsync()
    {
        var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");
        var inspection = new InspectionFakes();
        var server = await BuildIpBillingServerAsync(
            coreHttpClient,
            new StubTransformerResolver(new Dictionary<(string, string), Guid>()),
            new StubWorkbookReader(OneOficioRow),
            decorateOrderRepository: repo => new HidingOrderRepository(repo),
            inspection: inspection);
        return new OficioHeaderHost(server, coreServer, coreHttpClient, inspection);
    }

    [Fact]
    public async Task OficioHeader_AfterUpload_BeforeAnyCalculate_AnswersTheNumero_WithoutCalculating()
    {
        using var host = await BuildOficioHeaderHostAsync();
        var order = await host.CreateOficioAsync();
        await host.UploadAsync(order.Id, "OF-2026-689");

        var response = await host.GetHeaderAsync(order.Id);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var header = (await response.Content.ReadFromJsonAsync<OficioHeaderView>())!;
        header.Should().Be(new OficioHeaderView(
            order.Id, host.Inspection.Municipios.SaoPaulo.Id, "2026-03", "OF-2026-689", IsValidated: false));
        var stored = (await host.Orders.GetByIdAsync(order.Id))!;
        stored.Status.Should().Be(IpBillingWorkflowGraph.Carregado, "reading the header never calculates");
        stored.ActionLog.Should().NotContain(a => a.Action == IpBillingActions.Calculate);
        (await host.Inspection.Oficios.GetLinesAsync(order.Id)).Should().OnlyContain(l => l.Agregado == 0 && l.Retroativo == 0);
    }

    [Fact]
    public async Task OficioHeader_OrderCreatedButNotUploaded_Returns404()
    {
        using var host = await BuildOficioHeaderHostAsync();
        var order = await host.CreateOficioAsync();

        var response = await host.GetHeaderAsync(order.Id);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task OficioHeader_UnknownOrder_Returns404()
    {
        using var host = await BuildOficioHeaderHostAsync();

        var response = await host.GetHeaderAsync(Guid.NewGuid().ToString());

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task OficioHeader_OrderNotVisibleToTheCaller_Returns404_ThoughItsHeaderIsStored()
    {
        using var host = await BuildOficioHeaderHostAsync();
        var order = await host.CreateOficioAsync();
        await host.UploadAsync(order.Id, "OF-2026-689");
        host.Orders.Hidden.Add(order.Id); // another organization's order: the tenant-scoped repository doesn't return it

        var response = await host.GetHeaderAsync(order.Id);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("OF-2026-689");
        (await host.Inspection.Oficios.GetHeaderAsync(order.Id))!.NumeroPrefeitura.Should().Be("OF-2026-689");
    }

    [Fact]
    public async Task OficioHeader_AfterSupersede_HasNoNumero()
    {
        using var host = await BuildOficioHeaderHostAsync();
        var order = await host.CreateOficioAsync();
        await host.UploadAsync(order.Id, "OF-2026-689");
        var supersede = await host.Client.PostAsJsonAsync(
            new Uri($"/api/ip-billing/oficio/{order.Id}/supersede", UriKind.Relative),
            new IpBillingOficioRestApiExtensions.OficioSupersedeRequest("auditor"));
        supersede.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var response = await host.GetHeaderAsync(order.Id);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var header = (await response.Content.ReadFromJsonAsync<OficioHeaderView>())!;
        header.ServiceOrderId.Should().Be(order.Id);
        header.NumeroPrefeitura.Should().BeNull();
    }

    [Fact]
    public async Task LevantamentoCalculate_UnresolvedTransformerCode_ReportsTogetherInResponseWithoutBlockingBilling()
    {
        using var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");

        var transformerResolver = new StubTransformerResolver(new Dictionary<(string, string), Guid>());

        var rawRows = new List<IReadOnlyList<string?>>
        {
            new string?[] { "Código de Instalação", "Tipo de Lâmpada", "Potência (W)", "Quantidade" },
            new string?[] { "INST-UNKNOWN-1", "LD", "100", "10" },
            new string?[] { "INST-UNKNOWN-2", "LD", "100", "5" },
        };

        using var ipBillingServer = await BuildIpBillingServerAsync(coreHttpClient, transformerResolver, new StubWorkbookReader(rawRows));
        using var ipBillingClient = ipBillingServer.CreateClient();

        var createResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/orders", UriKind.Relative),
            new IpBillingRestApiExtensions.CreateOrderRequest(IpBillingOrderTypes.LevantamentoId, "Levantamento", "3550308", "2026-03", null, "tester"));
        var order = await createResp.Content.ReadFromJsonAsync<ServiceOrder>();

        using var uploadContent = new MultipartFormDataContent();
        uploadContent.Add(new ByteArrayContent([0x01]), "file", "levantamento.xlsx");
        var uploadResp = await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/levantamento/{order!.Id}/upload", UriKind.Relative), uploadContent);
        uploadResp.EnsureSuccessStatusCode();

        var calcResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/levantamento/{order.Id}/calculate", UriKind.Relative),
            new IpBillingLevantamentoRestApiExtensions.LevantamentoCalculateRequest(new DateOnly(2026, 3, 31), "tester"));
        calcResp.EnsureSuccessStatusCode();
        var calcResult = await calcResp.Content.ReadFromJsonAsync<LevantamentoCalculationResult>();

        calcResult!.UnresolvedCodigosInstalacao.Should().BeEquivalentTo(["INST-UNKNOWN-1", "INST-UNKNOWN-2"]);
        // Billing still proceeds for unresolved transformers — a map/GIS gap doesn't lose kWh.
        calcResult.NormalKwh.Should().BeGreaterThan(0m);
    }

    [Fact]
    public async Task LevantamentoUpload_MalformedRows_RejectedWithStructuredRowErrors()
    {
        using var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");

        var rawRows = new List<IReadOnlyList<string?>>
        {
            new string?[] { "Código de Instalação", "Tipo de Lâmpada", "Potência (W)", "Quantidade" },
            new string?[] { "INST-001", "NOPE", "100", "10" },  // bad lamp type
            new string?[] { null, "LD", "100", "10" },          // missing código
        };

        using var ipBillingServer = await BuildIpBillingServerAsync(
            coreHttpClient, new StubTransformerResolver(new Dictionary<(string, string), Guid>()), new StubWorkbookReader(rawRows));
        using var ipBillingClient = ipBillingServer.CreateClient();

        var createResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/orders", UriKind.Relative),
            new IpBillingRestApiExtensions.CreateOrderRequest(IpBillingOrderTypes.LevantamentoId, "Levantamento", "3550308", "2026-03", null, "tester"));
        var order = await createResp.Content.ReadFromJsonAsync<ServiceOrder>();

        using var uploadContent = new MultipartFormDataContent();
        uploadContent.Add(new ByteArrayContent([0x01]), "file", "levantamento.xlsx");
        var uploadResp = await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/levantamento/{order!.Id}/upload", UriKind.Relative), uploadContent);

        uploadResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await uploadResp.Content.ReadAsStringAsync();
        body.Should().Contain("Tipo de Lâmpada");
        body.Should().Contain("Código de Instalação");
    }

    [Fact]
    public async Task FaturamentoManualEntry_NewPair_CreatesThenRejectsOnRetry()
    {
        using var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");
        using var ipBillingServer = await BuildIpBillingServerAsync(
            coreHttpClient, new StubTransformerResolver(new Dictionary<(string, string), Guid>()));
        using var ipBillingClient = ipBillingServer.CreateClient();

        var municipioId = Guid.NewGuid();
        var createResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/faturamentos/manual-entry", UriKind.Relative),
            new IpBillingFaturamentoRestApiExtensions.ManualEntryRequest(municipioId, "2026-03", 500m, "operator-1"));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createResp.Content.ReadFromJsonAsync<Faturamento>();
        created!.KwhFaturado.Should().Be(500m);

        // Manual entry is insert-only — a second call for the same (município, competência)
        // must be rejected, not silently overwrite the first entry.
        var retryResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/faturamentos/manual-entry", UriKind.Relative),
            new IpBillingFaturamentoRestApiExtensions.ManualEntryRequest(municipioId, "2026-03", 999m, "operator-2"));
        retryResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflict = await retryResp.Content.ReadFromJsonAsync<IpBillingFaturamentoRestApiExtensions.FaturamentoAlreadyPostedResponse>();
        conflict!.MunicipioId.Should().Be(municipioId);
        conflict.Competencia.Should().Be("2026-03");
    }

    [Fact]
    public async Task FaturamentoBatchLoad_ExistingAndNewPairs_InsertsNewAndSkipsExistingWithLegacyMessage()
    {
        using var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");
        using var ipBillingServer = await BuildIpBillingServerAsync(
            coreHttpClient, new StubTransformerResolver(new Dictionary<(string, string), Guid>()));
        using var ipBillingClient = ipBillingServer.CreateClient();

        var existingMunicipio = Guid.NewGuid();
        (await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/faturamentos/manual-entry", UriKind.Relative),
            new IpBillingFaturamentoRestApiExtensions.ManualEntryRequest(existingMunicipio, "2026-03", 100m, "seed")))
            .EnsureSuccessStatusCode();

        var newMunicipio = Guid.NewGuid();
        var batchResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/faturamentos/batch-load", UriKind.Relative),
            new IpBillingFaturamentoRestApiExtensions.BatchRequest(
                [
                    new FaturamentoBatchItem(newMunicipio, "2026-03", 200m),
                    new FaturamentoBatchItem(existingMunicipio, "2026-03", 999m),
                ],
                "batch-operator"));
        batchResp.EnsureSuccessStatusCode();
        var result = await batchResp.Content.ReadFromJsonAsync<FaturamentoBatchResult>();

        result!.Applied.Should().ContainSingle(f => f.MunicipioId == newMunicipio && f.KwhFaturado == 200m);
        result.Skipped.Should().ContainSingle(s => s.MunicipioId == existingMunicipio && s.Reason == "Faturamento já cadastrado");
    }

    [Fact]
    public async Task FaturamentoRecarga_ExistingAndMissingPairs_UpdatesExistingAndSkipsMissingWithLegacyMessage()
    {
        using var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");
        using var ipBillingServer = await BuildIpBillingServerAsync(
            coreHttpClient, new StubTransformerResolver(new Dictionary<(string, string), Guid>()));
        using var ipBillingClient = ipBillingServer.CreateClient();

        var existingMunicipio = Guid.NewGuid();
        (await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/faturamentos/manual-entry", UriKind.Relative),
            new IpBillingFaturamentoRestApiExtensions.ManualEntryRequest(existingMunicipio, "2026-03", 100m, "seed")))
            .EnsureSuccessStatusCode();

        var missingMunicipio = Guid.NewGuid();
        var recargaResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/faturamentos/recarga", UriKind.Relative),
            new IpBillingFaturamentoRestApiExtensions.BatchRequest(
                [
                    new FaturamentoBatchItem(existingMunicipio, "2026-03", 777m),
                    new FaturamentoBatchItem(missingMunicipio, "2026-03", 200m),
                ],
                "recarga-operator"));
        recargaResp.EnsureSuccessStatusCode();
        var result = await recargaResp.Content.ReadFromJsonAsync<FaturamentoBatchResult>();

        result!.Applied.Should().ContainSingle(f => f.MunicipioId == existingMunicipio && f.KwhFaturado == 777m);
        result.Skipped.Should().ContainSingle(s => s.MunicipioId == missingMunicipio && s.Reason == "Faturamento inexistente");

        // Query/consulta endpoint: by município+competência should reflect the update.
        var queryResp = await ipBillingClient.GetAsync(
            new Uri($"/api/ip-billing/faturamentos/{existingMunicipio}/consulta?competencia=2026-03", UriKind.Relative));
        queryResp.EnsureSuccessStatusCode();
        var queried = await queryResp.Content.ReadFromJsonAsync<List<Faturamento>>();
        queried.Should().ContainSingle(f => f.KwhFaturado == 777m);
    }

    // ── XD01-683: the responses name the município and the existing order instead of their ids ──

    private static readonly Guid SaoPauloId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static async Task<(TestServer Core, TestServer IpBilling, HttpClient Client)> StartFaturamentoHostAsync()
    {
        var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");
        var ipBillingServer = await BuildIpBillingServerAsync(
            coreHttpClient, new StubTransformerResolver(new Dictionary<(string, string), Guid>()));
        return (coreServer, ipBillingServer, ipBillingServer.CreateClient());
    }

    [Fact]
    public async Task OficioUpload_DuplicateNumero_ConflictBodyNamesTheMunicipioAndTheExistingOrder_WithoutRawIdsInItsMessage()
    {
        using var coreServer = await BuildCoreServerAsync(new TestAssetProvider());
        using var coreHttpClient = coreServer.CreateClient();
        coreHttpClient.BaseAddress = new Uri(coreServer.BaseAddress, "api/geoassets/");
        var rawRows = new List<IReadOnlyList<string?>>
        {
            new string?[] { "Código de Instalação", "Grupo de Operação", "Quantidade" },
            new string?[] { "INST-001", "1", "5" },
        };
        using var ipBillingServer = await BuildIpBillingServerAsync(
            coreHttpClient, new StubTransformerResolver(new Dictionary<(string, string), Guid>()), new StubWorkbookReader(rawRows));
        using var ipBillingClient = ipBillingServer.CreateClient();

        async Task<ServiceOrder> CreateOrderAsync(string title)
        {
            var resp = await ipBillingClient.PostAsJsonAsync(
                new Uri("/api/ip-billing/orders", UriKind.Relative),
                new IpBillingRestApiExtensions.CreateOrderRequest(IpBillingOrderTypes.OficioId, title, "3550308", "2026-03", null, "tester"));
            return (await resp.Content.ReadFromJsonAsync<ServiceOrder>())!;
        }

        var first = await CreateOrderAsync("Ofício de março");
        using var upload1 = new MultipartFormDataContent { { new ByteArrayContent([0x01]), "file", "oficio1.xlsx" } };
        (await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/oficio/{first.Id}/upload?numeroPrefeitura=OF-2026-683", UriKind.Relative), upload1))
            .EnsureSuccessStatusCode();

        var second = await CreateOrderAsync("Ofício corretivo");
        using var upload2 = new MultipartFormDataContent { { new ByteArrayContent([0x01]), "file", "oficio2.xlsx" } };
        var conflict = await ipBillingClient.PostAsync(
            new Uri($"/api/ip-billing/oficio/{second.Id}/upload?numeroPrefeitura=OF-2026-683", UriKind.Relative), upload2);

        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var body = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
        var root = body.RootElement;
        root.GetProperty("municipioName").GetString().Should().Be("São Paulo");
        root.GetProperty("existingOrderTitle").GetString().Should().Be("Ofício de março");
        root.GetProperty("municipioId").GetGuid().Should().Be(SaoPauloId, "the structured fields stay");
        root.GetProperty("numeroPrefeitura").GetString().Should().Be("OF-2026-683");
        root.GetProperty("existingServiceOrderId").GetString().Should().Be(first.Id);
        var message = root.GetProperty("message").GetString();
        message.Should().Contain("São Paulo").And.Contain("Ofício de março");
        message.Should().NotContain(SaoPauloId.ToString()).And.NotContain(first.Id);
    }

    [Fact]
    public async Task FaturamentoManualEntryAndConsulta_NameTheMunicipio()
    {
        var (core, ipBilling, client) = await StartFaturamentoHostAsync();
        using var _ = core;
        using var __ = ipBilling;
        using var ___ = client;

        var created = await client.PostAsJsonAsync(
            new Uri("/api/ip-billing/faturamentos/manual-entry", UriKind.Relative),
            new IpBillingFaturamentoRestApiExtensions.ManualEntryRequest(SaoPauloId, "2026-03", 500m, "operator-1"));
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        using (var createdBody = JsonDocument.Parse(await created.Content.ReadAsStringAsync()))
        {
            createdBody.RootElement.GetProperty("municipioName").GetString().Should().Be("São Paulo");
            createdBody.RootElement.GetProperty("municipioUf").GetString().Should().Be("SP");
        }

        var consulta = await client.GetAsync(
            new Uri($"/api/ip-billing/faturamentos/{SaoPauloId}/consulta?competencia=2026-03", UriKind.Relative));
        consulta.EnsureSuccessStatusCode();
        var byCompetencia = await consulta.Content.ReadFromJsonAsync<List<Faturamento>>();
        byCompetencia.Should().ContainSingle().Which.MunicipioName.Should().Be("São Paulo");

        var all = await client.GetAsync(new Uri($"/api/ip-billing/faturamentos/{SaoPauloId}/consulta", UriKind.Relative));
        all.EnsureSuccessStatusCode();
        var everyCompetencia = await all.Content.ReadFromJsonAsync<List<Faturamento>>();
        everyCompetencia.Should().ContainSingle().Which.MunicipioUf.Should().Be("SP");
    }

    [Fact]
    public async Task FaturamentoBatchLoad_NamesTheMunicipioOfAppliedRowsAndSkips_AndLeavesAnUnknownOneUnnamed()
    {
        var (core, ipBilling, client) = await StartFaturamentoHostAsync();
        using var _ = core;
        using var __ = ipBilling;
        using var ___ = client;
        (await client.PostAsJsonAsync(
            new Uri("/api/ip-billing/faturamentos/manual-entry", UriKind.Relative),
            new IpBillingFaturamentoRestApiExtensions.ManualEntryRequest(SaoPauloId, "2026-03", 100m, "seed")))
            .EnsureSuccessStatusCode();
        var unknown = Guid.NewGuid();

        var batch = await client.PostAsJsonAsync(
            new Uri("/api/ip-billing/faturamentos/batch-load", UriKind.Relative),
            new IpBillingFaturamentoRestApiExtensions.BatchRequest(
                [
                    new FaturamentoBatchItem(SaoPauloId, "2026-03", 999m),
                    new FaturamentoBatchItem(SaoPauloId, "2026-04", 200m),
                    new FaturamentoBatchItem(unknown, "2026-03", 300m),
                ],
                "batch-operator"));
        batch.EnsureSuccessStatusCode();

        using var body = JsonDocument.Parse(await batch.Content.ReadAsStringAsync());
        var skipped = body.RootElement.GetProperty("skipped").EnumerateArray().Single();
        skipped.GetProperty("municipioId").GetGuid().Should().Be(SaoPauloId);
        skipped.GetProperty("municipioName").GetString().Should().Be("São Paulo");
        skipped.GetProperty("municipioUf").GetString().Should().Be("SP");
        var applied = body.RootElement.GetProperty("applied").EnumerateArray().ToList();
        applied.Single(f => f.GetProperty("municipioId").GetGuid() == SaoPauloId)
            .GetProperty("municipioName").GetString().Should().Be("São Paulo");
        var unnamed = applied.Single(f => f.GetProperty("municipioId").GetGuid() == unknown);
        (unnamed.TryGetProperty("municipioName", out var name) ? name.GetString() : null).Should().BeNull();
    }

    [Fact]
    public async Task FaturamentoRecarga_NamesTheMunicipioOfAppliedRows_AndLeavesAnUnknownSkipUnnamed()
    {
        var (core, ipBilling, client) = await StartFaturamentoHostAsync();
        using var _ = core;
        using var __ = ipBilling;
        using var ___ = client;
        (await client.PostAsJsonAsync(
            new Uri("/api/ip-billing/faturamentos/manual-entry", UriKind.Relative),
            new IpBillingFaturamentoRestApiExtensions.ManualEntryRequest(SaoPauloId, "2026-03", 100m, "seed")))
            .EnsureSuccessStatusCode();
        var unknown = Guid.NewGuid();

        var recarga = await client.PostAsJsonAsync(
            new Uri("/api/ip-billing/faturamentos/recarga", UriKind.Relative),
            new IpBillingFaturamentoRestApiExtensions.BatchRequest(
                [new FaturamentoBatchItem(SaoPauloId, "2026-03", 777m), new FaturamentoBatchItem(unknown, "2026-03", 1m)],
                "recarga-operator"));
        recarga.EnsureSuccessStatusCode();

        var result = await recarga.Content.ReadFromJsonAsync<FaturamentoBatchResult>();
        var applied = result!.Applied.Should().ContainSingle().Which;
        applied.MunicipioName.Should().Be("São Paulo");
        applied.MunicipioUf.Should().Be("SP");
        var skipped = result.Skipped.Should().ContainSingle().Which;
        skipped.MunicipioId.Should().Be(unknown);
        skipped.MunicipioName.Should().BeNull();
        skipped.MunicipioUf.Should().BeNull();
    }

    // ── XD01-301: Fiscalização/Ofício validation posts points→kWh to the Faturamento ledger ──

    private sealed record InspectionFlow(string Route, string OrderTypeId, string UploadQuery);

    private static readonly InspectionFlow FiscalizacaoFlow = new("fiscalizacao", IpBillingOrderTypes.FiscalizacaoId, string.Empty);
    private static readonly InspectionFlow OficioFlow = new("oficio", IpBillingOrderTypes.OficioId, "?numeroPrefeitura=OF-2026-301");

    private static InspectionFlow FlowOf(string route) =>
        string.Equals(route, "oficio", StringComparison.Ordinal) ? OficioFlow : FiscalizacaoFlow;

    /// <summary>The fields both flows' validation results share, as the REST body carries them.</summary>
    private sealed record InspectionValidationBody(
        string Status, Faturamento? Faturamento, decimal DeltaKwh, bool IsProvisional, int ExactPoints, int ProvisionalPoints);

    private sealed record ConversionProblemBody(string Code, string Message, string? LampCode, int? WattageW);

    private static readonly string?[] LampSheetHeader =
        ["Código de Instalação", "Grupo de Operação", "Quantidade", "Tipo de Lâmpada", "Potência (W)"];

    // The stub chart bills VS 100 W at 110 W; 2026-03 has 31 days.
    // 10 × 110 × 11.8667 × 31 ÷ 1000 = 404.65447 → 404.6545.
    private const decimal TenVs100PointsMarchKwh = 404.6545m;

    /// <summary>
    /// The legacy sheet of the two happy-path tests (groups 1..4 = 10, 3, 2, 1, no lamp
    /// columns) converts at the stub chart's mean of 80 W per point (LD 50 W and VS 110 W):
    /// (10 − 3) × 80 × 11.8667 × 31 ÷ 1000 + (2 − 1) × 80 × 12.1333 × 31 ÷ 1000 = 236.0965.
    /// </summary>
    private static void AssertLegacySheetPostedProvisionally(
        Faturamento? faturamento, decimal deltaKwh, bool isProvisional, int exactPoints, int provisionalPoints)
    {
        deltaKwh.Should().Be(236.0965m);
        isProvisional.Should().BeTrue("no row carried lamp detail");
        exactPoints.Should().Be(0);
        provisionalPoints.Should().Be(16);
        faturamento.Should().NotBeNull();
        faturamento!.KwhFaturado.Should().Be(236.0965m);
        faturamento.Competencia.Should().Be("2026-03");
    }

    private static Task<TestServer> BuildInspectionServerAsync(
        IReadOnlyList<IReadOnlyList<string?>>? rawRows,
        InspectionFakes inspection,
        Func<IServiceOrderRepository, IServiceOrderRepository>? decorateOrderRepository = null)
    {
        // The Core server is never reached by these flows; an unrouted client keeps the host's
        // IGeoCoreClient registration satisfiable.
        var coreHttpClient = new HttpClient { BaseAddress = new Uri("http://core.invalid/api/geoassets/") };
        return BuildIpBillingServerAsync(
            coreHttpClient,
            new StubTransformerResolver(new Dictionary<(string, string), Guid>()),
            rawRows is null ? null : new StubWorkbookReader(rawRows),
            decorateOrderRepository,
            inspection);
    }

    private static async Task<ServiceOrder> CreateInspectionOrderAsync(HttpClient client, InspectionFlow flow)
    {
        var createResp = await client.PostAsJsonAsync(
            new Uri("/api/ip-billing/orders", UriKind.Relative),
            new IpBillingRestApiExtensions.CreateOrderRequest(flow.OrderTypeId, flow.Route, "3550308", "2026-03", null, "tester"));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await createResp.Content.ReadFromJsonAsync<ServiceOrder>())!;
    }

    private static async Task<HttpResponseMessage> UploadInspectionAsync(
        HttpClient client, InspectionFlow flow, string orderId, byte[]? workbook = null)
    {
        using var uploadContent = new MultipartFormDataContent();
        uploadContent.Add(new ByteArrayContent(workbook ?? [0x01, 0x02]), "file", $"{flow.Route}.xlsx");
        return await client.PostAsync(
            new Uri($"/api/ip-billing/{flow.Route}/{orderId}/upload{flow.UploadQuery}", UriKind.Relative), uploadContent);
    }

    private static async Task<ServiceOrder> CreateUploadCalculateAsync(HttpClient client, InspectionFlow flow)
    {
        var order = await CreateInspectionOrderAsync(client, flow);
        (await UploadInspectionAsync(client, flow, order.Id)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(
            new Uri($"/api/ip-billing/{flow.Route}/{order.Id}/calculate", UriKind.Relative), new { performedBy = "tester" }))
            .EnsureSuccessStatusCode();
        return order;
    }

    private static Task<HttpResponseMessage> PostValidateAsync(HttpClient client, InspectionFlow flow, string orderId) =>
        client.PostAsJsonAsync(
            new Uri($"/api/ip-billing/{flow.Route}/{orderId}/validate", UriKind.Relative), new { performedBy = "auditor" });

    private static async Task<string> GetOrderStatusAsync(HttpClient client, string orderId)
    {
        var order = await client.GetFromJsonAsync<ServiceOrder>(new Uri($"/api/ip-billing/orders/{orderId}", UriKind.Relative));
        return order!.Status;
    }

    /// <summary>
    /// Mirrors <see cref="LevantamentoValidate_CrashAfterLedgerWriteBeforeOrderTransition_IsSafeToRetry"/>
    /// for the two inspection flows (VAL-B3): the kWh delta is posted, the order-transition call
    /// then fails, and the retried validate neither double-posts nor reconverts.
    /// </summary>
    private static async Task AssertValidateCrashIsSafeToRetryAsync(InspectionFlow flow)
    {
        var inspection = new InspectionFakes();
        FaultInjectingOrderRepository? faultRepo = null;
        // The lamp columns D/E of the sheet reach the parser: the conversion below is exact.
        using var server = await BuildInspectionServerAsync(
            [LampSheetHeader, new string?[] { "INST-001", "1", "10", "VS", "100" }],
            inspection,
            real =>
            {
                faultRepo = new FaultInjectingOrderRepository(real);
                return faultRepo;
            });
        using var client = server.CreateClient();
        var order = await CreateUploadCalculateAsync(client, flow);

        // Arm the fault, then validate: the ledger write commits, then the order transition throws.
        faultRepo!.FaultArmed = true;
        var failed = await PostValidateAsync(client, flow, order.Id);
        failed.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // The real, non-rolled-back state: posted, yet still Calculado.
        (await GetOrderStatusAsync(client, order.Id)).Should().Be(IpBillingWorkflowGraph.Calculado);
        var posting = inspection.Faturamentos.Postings.Should().ContainSingle().Which;
        posting.ServiceOrderId.Should().Be(order.Id);
        posting.Mode.Should().Be(FaturamentoPostingMode.Accumulate);
        posting.DeltaOrBaselineKwh.Should().Be(TenVs100PointsMarchKwh);
        posting.IsProvisional.Should().BeFalse();

        // Disarm and retry the identical call: no double-post, and the transition completes.
        faultRepo.FaultArmed = false;
        var retry = await PostValidateAsync(client, flow, order.Id);
        retry.EnsureSuccessStatusCode();
        var retryResult = (await retry.Content.ReadFromJsonAsync<InspectionValidationBody>())!;
        retryResult.Status.Should().Be(IpBillingWorkflowGraph.Validado);
        retryResult.DeltaKwh.Should().Be(TenVs100PointsMarchKwh);
        retryResult.IsProvisional.Should().BeFalse();
        retryResult.ExactPoints.Should().Be(10);
        retryResult.Faturamento!.KwhFaturado.Should().Be(TenVs100PointsMarchKwh,
            "the retry must not accumulate the already-committed delta a second time");
        inspection.Faturamentos.Postings.Should().ContainSingle();
        (await GetOrderStatusAsync(client, order.Id)).Should().Be(IpBillingWorkflowGraph.Validado);

        // Validating an already-Validado order is a pure report (VAL-B4).
        var again = await PostValidateAsync(client, flow, order.Id);
        again.EnsureSuccessStatusCode();
        (await again.Content.ReadFromJsonAsync<InspectionValidationBody>()).Should().BeEquivalentTo(retryResult);
        inspection.Faturamentos.Postings.Should().ContainSingle();
    }

    [Fact]
    public Task FiscalizacaoValidate_CrashAfterLedgerWriteBeforeOrderTransition_IsSafeToRetry() =>
        AssertValidateCrashIsSafeToRetryAsync(FiscalizacaoFlow);

    [Fact]
    public Task OficioValidate_CrashAfterLedgerWriteBeforeOrderTransition_IsSafeToRetry() =>
        AssertValidateCrashIsSafeToRetryAsync(OficioFlow);

    [Theory]
    [InlineData("fiscalizacao")]
    [InlineData("oficio")]
    public async Task InspectionValidate_MunicipioWithDistribuidoraChart_ConvertsWithThatChart_EndToEndOverRest(string route)
    {
        var flow = FlowOf(route);
        var inspection = new InspectionFakes();
        using var server = await BuildInspectionServerAsync(
            [LampSheetHeader, new string?[] { "INST-001", "1", "10", "VS", "100" }, new string?[] { "INST-001", "1", "2" }],
            inspection);
        using var client = server.CreateClient();

        // Reference data through the new REST routes: a Distribuidora whose chart bills VS 100 W at 130 W.
        var created = await client.PostAsJsonAsync(
            new Uri("/api/ip-billing/distribuidoras", UriKind.Relative), new { organizationId = Guid.NewGuid(), name = "Enel SP" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var distribuidora = (await created.Content.ReadFromJsonAsync<Distribuidora>())!;
        (await client.PutAsJsonAsync(
            new Uri($"/api/ip-billing/distribuidoras/{distribuidora.Id}/lamp-wattages", UriKind.Relative),
            new { code = LampTypeCode.VS, wattageW = 100, ballastLossW = 30m })).EnsureSuccessStatusCode();
        inspection.Municipios.SaoPaulo.DistribuidoraId = distribuidora.Id;

        var order = await CreateUploadCalculateAsync(client, flow);
        var response = await PostValidateAsync(client, flow, order.Id);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = (await response.Content.ReadFromJsonAsync<InspectionValidationBody>())!;
        // 10 exact points at 130 W + 2 lamp-less points at the Distribuidora chart's mean (its only row, 130 W):
        // 12 × 130 × 11.8667 × 31 ÷ 1000 = 573.8736.
        result.DeltaKwh.Should().Be(573.8736m);
        result.ExactPoints.Should().Be(10);
        result.ProvisionalPoints.Should().Be(2);
        result.IsProvisional.Should().BeTrue();
        result.Faturamento!.MunicipioId.Should().Be(inspection.Municipios.SaoPaulo.Id);
        result.Faturamento.KwhFaturado.Should().Be(573.8736m);
        inspection.Faturamentos.Postings.Should().ContainSingle().Which.IsProvisional.Should().BeTrue();
    }

    [Theory]
    [InlineData("fiscalizacao")]
    [InlineData("oficio")]
    public async Task InspectionValidate_LampNotInAnyChart_Returns422_WithAClearMessage_AndPostsNothing(string route)
    {
        var flow = FlowOf(route);
        var inspection = new InspectionFakes();
        using var server = await BuildInspectionServerAsync(
            [LampSheetHeader, new string?[] { "INST-001", "1", "10", "MV", "400" }], inspection);
        using var client = server.CreateClient();
        var order = await CreateUploadCalculateAsync(client, flow);

        var response = await PostValidateAsync(client, flow, order.Id);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var problem = (await response.Content.ReadFromJsonAsync<ConversionProblemBody>())!;
        problem.Code.Should().Be("lamp-not-in-chart");
        problem.LampCode.Should().Be("MV");
        problem.WattageW.Should().Be(400);
        problem.Message.Should().Contain("MV").And.Contain("400").And.Contain("chart");
        inspection.Faturamentos.Postings.Should().BeEmpty();
        (await GetOrderStatusAsync(client, order.Id)).Should().Be(IpBillingWorkflowGraph.Calculado);
    }

    [Theory]
    [InlineData("fiscalizacao")]
    [InlineData("oficio")]
    public async Task InspectionValidate_NoChartToAverage_Returns422_WithAClearMessage_AndPostsNothing(string route)
    {
        var flow = FlowOf(route);
        var inspection = new InspectionFakes { LampTypes = new EmptyLampTypeRepository() };
        using var server = await BuildInspectionServerAsync(
            [LampSheetHeader, new string?[] { "INST-001", "1", "10" }], inspection);
        using var client = server.CreateClient();
        var order = await CreateUploadCalculateAsync(client, flow);

        var response = await PostValidateAsync(client, flow, order.Id);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var problem = (await response.Content.ReadFromJsonAsync<ConversionProblemBody>())!;
        problem.Code.Should().Be("standard-wattage-unavailable");
        problem.Message.Should().NotBeNullOrWhiteSpace();
        problem.LampCode.Should().BeNull();
        inspection.Faturamentos.Postings.Should().BeEmpty();
        (await GetOrderStatusAsync(client, order.Id)).Should().Be(IpBillingWorkflowGraph.Calculado);
    }

    [Fact]
    public async Task FiscalizacaoValidate_InconsistentStoredLine_Returns400_WithAClearMessage_AndPostsNothing()
    {
        var inspection = new InspectionFakes();
        using var server = await BuildInspectionServerAsync(
            [LampSheetHeader, new string?[] { "INST-001", "1", "10", "VS", "100" }], inspection);
        using var client = server.CreateClient();
        var order = await CreateUploadCalculateAsync(client, FiscalizacaoFlow);
        (await inspection.Fiscalizacoes.GetLinesAsync(order.Id)).Single().LampDetails[0].Quantity = 11;

        var response = await PostValidateAsync(client, FiscalizacaoFlow, order.Id);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("INST-001").And.Contain("lamp detail");
        inspection.Faturamentos.Postings.Should().BeEmpty();
    }

    [Fact]
    public async Task OficioValidate_InconsistentStoredLine_Returns400_WithAClearMessage_AndPostsNothing()
    {
        var inspection = new InspectionFakes();
        using var server = await BuildInspectionServerAsync(
            [LampSheetHeader, new string?[] { "INST-001", "1", "10", "VS", "100" }], inspection);
        using var client = server.CreateClient();
        var order = await CreateUploadCalculateAsync(client, OficioFlow);
        (await inspection.Oficios.GetLinesAsync(order.Id)).Single().LampDetails[0].Quantity = 11;

        var response = await PostValidateAsync(client, OficioFlow, order.Id);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("INST-001").And.Contain("lamp detail");
        inspection.Faturamentos.Postings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("fiscalizacao")]
    [InlineData("oficio")]
    public async Task InspectionUpload_BadLampColumns_RejectedWithStructuredRowErrors(string route)
    {
        var flow = FlowOf(route);
        using var server = await BuildInspectionServerAsync(
            [
                LampSheetHeader,
                new string?[] { "INST-001", "1", "10", "XX", "100" },
                new string?[] { "INST-002", "1", "10", "VS", null },
                new string?[] { "INST-003", "1", "10", null, "70" },
                new string?[] { "INST-004", "1", "10", "VS", "70.5" },
            ],
            new InspectionFakes());
        using var client = server.CreateClient();
        var order = await CreateInspectionOrderAsync(client, flow);

        var response = await UploadInspectionAsync(client, flow, order.Id);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray()
            .Select(e => (Row: e.GetProperty("rowNumber").GetInt32(), Column: e.GetProperty("column").GetString()))
            .ToList();
        errors.Should().Equal(
            (2, "Tipo de Lâmpada"), (3, "Potência (W)"), (4, "Tipo de Lâmpada"), (5, "Potência (W)"));
    }

    private static byte[] BuildWorkbook(params string?[][] rows)
    {
        using var workbook = new ClosedXML.Excel.XLWorkbook();
        var sheet = workbook.AddWorksheet("Planilha1");
        for (var r = 0; r < rows.Length; r++)
        {
            for (var c = 0; c < rows[r].Length; c++)
            {
                if (rows[r][c] is { } value) sheet.Cell(r + 1, c + 1).Value = value;
            }
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// Real .xlsx bytes through the real ClosedXML reader (no stub): columns D and E of the
    /// uploaded workbook reach the row parser and come back as the line's lamp detail.
    /// </summary>
    [Theory]
    [InlineData("fiscalizacao")]
    [InlineData("oficio")]
    public async Task InspectionUpload_RealWorkbook_PassesLampColumnsDAndEThroughToTheParser(string route)
    {
        var flow = FlowOf(route);
        var inspection = new InspectionFakes();
        using var server = await BuildInspectionServerAsync(rawRows: null, inspection);
        using var client = server.CreateClient();
        var order = await CreateInspectionOrderAsync(client, flow);
        var workbook = BuildWorkbook(
            ["Código de Instalação", "Grupo de Operação", "Quantidade", "Tipo de Lâmpada", "Potência (W)"],
            ["INST-001", "1", "6", "vs", "100"],
            ["INST-001", "1", "4", null, null],
            ["INST-002", "2", "3", "LD", "50"]);

        var upload = await UploadInspectionAsync(client, flow, order.Id, workbook);

        upload.StatusCode.Should().Be(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());
        var lampDetails = string.Equals(route, "oficio", StringComparison.Ordinal)
            ? (await inspection.Oficios.GetLinesAsync(order.Id))
                .SelectMany(l => l.LampDetails.Select(d => (l.CodigoInstalacao, (int)d.OperationGroup, d.Code, d.WattageW, d.Quantity))).ToList()
            : (await inspection.Fiscalizacoes.GetLinesAsync(order.Id))
                .SelectMany(l => l.LampDetails.Select(d => (l.CodigoInstalacao, (int)d.OperationGroup, d.Code, d.WattageW, d.Quantity))).ToList();
        lampDetails.Should().BeEquivalentTo(
        [
            ("INST-001", 1, LampTypeCode.VS, 100, 6),
            ("INST-002", 2, LampTypeCode.LD, 50, 3),
        ]);
    }

    [Theory]
    [InlineData("fiscalizacao")]
    [InlineData("oficio")]
    public async Task InspectionUpload_RealLegacyThreeColumnWorkbook_StillUploadsWithoutLampDetail(string route)
    {
        var flow = FlowOf(route);
        var inspection = new InspectionFakes();
        using var server = await BuildInspectionServerAsync(rawRows: null, inspection);
        using var client = server.CreateClient();
        var order = await CreateInspectionOrderAsync(client, flow);
        var workbook = BuildWorkbook(
            ["Código de Instalação", "Grupo de Operação", "Quantidade"],
            ["INST-001", "1", "10"],
            ["INST-001", "2", "3"]);

        var upload = await UploadInspectionAsync(client, flow, order.Id, workbook);

        upload.StatusCode.Should().Be(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());
        var lampDetailCount = string.Equals(route, "oficio", StringComparison.Ordinal)
            ? (await inspection.Oficios.GetLinesAsync(order.Id)).Sum(l => l.LampDetails.Count)
            : (await inspection.Fiscalizacoes.GetLinesAsync(order.Id)).Sum(l => l.LampDetails.Count);
        lampDetailCount.Should().Be(0);
    }

    private static async Task<IpBillingValidationResult> RunOrderCalculationAndValidationAsync(
        HttpClient ipBillingClient,
        string orderTypeId,
        int quantity)
    {
        var createResp = await ipBillingClient.PostAsJsonAsync(
            new Uri("/api/ip-billing/orders", UriKind.Relative),
            new IpBillingRestApiExtensions.CreateOrderRequest(orderTypeId, $"Order {orderTypeId}", "3550308", "2026-03", "INST-001", "tester"));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);

        var createdOrder = await createResp.Content.ReadFromJsonAsync<ServiceOrder>();
        createdOrder.Should().NotBeNull();

        var calcResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/orders/{createdOrder!.Id}/calculate", UriKind.Relative),
            new IpBillingCalculationRequest
            {
                CodigoInstalacao = "INST-001",
                NormalLamps      = [new IpLampLineItem(LampTypeCode.LD, 50, quantity)],
                ReferenceDate    = new DateOnly(2026, 3, 31),
                PerformedBy      = "tester",
            });
        calcResp.EnsureSuccessStatusCode();

        var calcResult = await calcResp.Content.ReadFromJsonAsync<IpBillingCalculationResult>();
        calcResult!.Status.Should().Be(IpBillingWorkflowGraph.Calculado);
        calcResult.ResolvedPoleCount.Should().Be(2);
        calcResult.Irregular24hKwh.Should().BeGreaterThan(0m);

        var valResp = await ipBillingClient.PostAsJsonAsync(
            new Uri($"/api/ip-billing/orders/{createdOrder.Id}/validate", UriKind.Relative),
            new IpBillingRestApiExtensions.ValidateOrderRequest("auditor"));
        valResp.EnsureSuccessStatusCode();

        return (await valResp.Content.ReadFromJsonAsync<IpBillingValidationResult>())!;
    }

    private static (IAssetProvider Provider, Guid TransformerId, Guid Pole1Id, Guid Pole2Id) SeedTestNetwork()
    {
        var provider = new TestAssetProvider();
        provider.AddAssetType(IpBillingAssetTypes.Transformador);
        provider.AddAssetType(IpBillingAssetTypes.Poste);
        provider.AddAssetType(IpBillingAssetTypes.LampGroup24h);

        var transformerId = Guid.NewGuid();
        var pole1Id = Guid.NewGuid();
        var pole2Id = Guid.NewGuid();

        provider.Add(new GeoFeature
        {
            Id = transformerId.ToString(),
            Geometry = new GeoPoint(-46.63, -23.55),
            Properties = new GeoFeatureProperties
            {
                Name = "TR-SP-01",
                AssetTypeId = IpBillingAssetTypes.Transformador.Id.ToString(),
            },
            Topology =
            [
                new TopoEdge { TargetId = pole1Id.ToString(), Kind = "feeds" },
                new TopoEdge { TargetId = pole2Id.ToString(), Kind = "feeds" },
            ],
        });
        provider.Add(new GeoFeature
        {
            Id = pole1Id.ToString(),
            Geometry = new GeoPoint(-46.631, -23.551),
            Properties = new GeoFeatureProperties { Name = "P-SP-01", AssetTypeId = IpBillingAssetTypes.Poste.Id.ToString() },
        });
        provider.Add(new GeoFeature
        {
            Id = pole2Id.ToString(),
            Geometry = new GeoPoint(-46.632, -23.552),
            Properties = new GeoFeatureProperties { Name = "P-SP-02", AssetTypeId = IpBillingAssetTypes.Poste.Id.ToString() },
        });
        provider.Add(new GeoFeature
        {
            Id = Guid.NewGuid().ToString(),
            Geometry = new GeoPoint(-46.633, -23.553),
            Properties = new GeoFeatureProperties
            {
                Name = "LG24-SP-01",
                AssetTypeId = IpBillingAssetTypes.LampGroup24h.Id.ToString(),
                CustomAttributes = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["scopeId"]   = "3550308",
                    ["lampType"]  = "VS",
                    ["wattageW"]  = "100",
                    ["quantity"]  = "2",
                    ["eventDate"] = "2026-01-15",
                },
            },
        });

        return (provider, transformerId, pole1Id, pole2Id);
    }

    private static async Task<TestServer> BuildCoreServerAsync(IAssetProvider provider)
    {
        var host = await new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddAuthentication("Test")
                        .AddScheme<AuthenticationSchemeOptions, NoOpAuthenticationHandler>("Test", _ => { });
                    services.AddAuthorization();
                    services.AddGeoAuthorizationPolicyBridge();
                    services.AddSingleton<IGeoAuthorizationService>(new AllowAllAuthorizationService());
                    services.AddSingleton<IOrganizationGrantRepository, NoOpGrantRepository>();
                    services.AddSingleton(provider);
                    services.AddSingleton<IDbContextFactory<GeoAssetsDbContext>, NoOpDbContextFactory>();
                    services.AddScoped<IAssetRenderQuery>(sp => new AssetProviderRenderQuery(sp.GetRequiredService<IAssetProvider>()));
                });
                webHost.Configure(app =>
                {
                    app.Use(async (ctx, next) =>
                    {
                        ctx.User = new ClaimsPrincipal(new ClaimsIdentity(
                            [new Claim(ClaimTypes.NameIdentifier, "test-user")], "TestScheme"));
                        await next();
                    });
                    app.UseRouting();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapGeoAssetsApi());
                });
            })
            .StartAsync();

        return host.GetTestServer();
    }

    private static async Task<TestServer> BuildIpBillingServerAsync(
        HttpClient coreHttpClient,
        ITransformerResolver transformerResolver,
        IWorkbookReader? workbookReader = null,
        Func<IServiceOrderRepository, IServiceOrderRepository>? decorateOrderRepository = null,
        InspectionFakes? inspection = null)
    {
        inspection ??= new InspectionFakes();

        var host = await new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddSingleton(TimeProvider.System);
                    services.AddOrderTypeRegistry(IpBillingOrderTypes.RegisterAll);
                    services.AddKernelTenantContext();
                    services.AddSingleton<IServiceOrderRepository>(sp =>
                    {
                        IServiceOrderRepository repo = new ValidatingServiceOrderRepository(
                            new InMemoryOrderRepository(),
                            sp.GetRequiredService<OrderTypeRegistry>());
                        return decorateOrderRepository?.Invoke(repo) ?? repo;
                    });
                    services.AddSingleton<IMunicipioRepository>(inspection.Municipios);
                    services.AddSingleton(inspection.LampTypes);
                    services.AddSingleton<IFaturamentoRepository>(inspection.Faturamentos);
                    services.AddSingleton<IDistribuidoraRepository>(inspection.Distribuidoras);
                    services.AddSingleton<IDistribuidoraLampWattageRepository>(inspection.Chart);
                    services.AddSingleton<IDistribuidoraLampWattageReader>(inspection.Chart);
                    services.AddSingleton<IDistribuidoraReader>(inspection.Distribuidoras);
                    services.AddSingleton<IInspectionPostingWindowWriter, NoInspectionPostingWindowWriter>();
                    services.AddScoped<IInspectionLedgerPoster, InspectionLedgerPoster>();
                    services.AddSingleton<IFaturamentoLedgerService, FaturamentoLedgerService>();
                    services.AddSingleton<IFaturamentoManualEntryService, FaturamentoManualEntryService>();
                    services.AddSingleton<IGeoCoreClient>(new RestGeoCoreClient(coreHttpClient));
                    services.AddSingleton(transformerResolver);
                    services.AddScoped<IPoleResolver, HttpPoleResolver>();
                    services.AddScoped<IIpBillingCalculationService, IpBillingCalculationService>();
                    services.AddSingleton<ILevantamentoRepository>(new InMemoryLevantamentoRepository());
                    services.AddSingleton<IInterveningOperationLookup, NullInterveningOperationLookup>();
                    services.AddScoped<ILevantamentoCalculationService, LevantamentoCalculationService>();
                    services.AddSingleton<IFiscalizacaoRepository>(inspection.Fiscalizacoes);
                    services.AddScoped<IFiscalizacaoCalculationService, FiscalizacaoCalculationService>();
                    services.AddSingleton<IOficioRepository>(inspection.Oficios);
                    services.AddScoped<IOficioCalculationService, OficioCalculationService>();
                    if (workbookReader is not null) services.AddSingleton(workbookReader);
                    else services.AddGeoAssetsXlsx();
                });
                webHost.Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints => endpoints.MapIpBillingApi());
                });
            })
            .StartAsync();

        return host.GetTestServer();
    }

    /// <summary>
    /// Returns pre-configured raw rows regardless of the uploaded bytes — TestHost-level
    /// routing tests exercise <see cref="IpBillingLevantamentoRestApiExtensions"/>'s multipart
    /// handling and <see cref="LevantamentoWorkbookRowParser"/> wiring, not ClosedXML's real
    /// .xlsx parsing (covered separately, at the provider level).
    /// </summary>
    private sealed class StubWorkbookReader(IReadOnlyList<IReadOnlyList<string?>> rows) : IWorkbookReader
    {
        public IReadOnlyList<IReadOnlyList<string?>> ReadRows(Stream workbookStream, string? worksheetName = null) => rows;
    }

    private sealed class StubTransformerResolver(
        IReadOnlyDictionary<(string IbgeCode, string CodigoInstalacao), Guid> mappings)
        : ITransformerResolver
    {
        public Task<Guid?> ResolveTransformerFeatureIdAsync(
            string municipioIbgeCode, string codigoInstalacao, CancellationToken ct = default) =>
            Task.FromResult(
                mappings.TryGetValue((municipioIbgeCode, codigoInstalacao), out var id)
                    ? (Guid?)id
                    : null);
    }

    /// <summary>
    /// The in-memory collaborators the XD01-301 points→kWh tests need to reach into (to seed a
    /// chart, point the município at a Distribuidora, corrupt a stored line, or count postings).
    /// A test that does not care simply lets <see cref="BuildIpBillingServerAsync"/> create one.
    /// </summary>
    private sealed class InspectionFakes
    {
        public InMemoryMunicipioRepository Municipios { get; } = new();
        public ILampTypeRepository LampTypes { get; init; } = new InMemoryLampTypeRepository();
        public InMemoryFaturamentoRepository Faturamentos { get; } = new();
        public InMemoryDistribuidoraRepository Distribuidoras { get; } = new();
        public InMemoryDistribuidoraLampWattageRepository Chart { get; } = new();
        public InMemoryFiscalizacaoRepository Fiscalizacoes { get; } = new();
        public InMemoryOficioRepository Oficios { get; } = new();
    }

    private sealed class EmptyLampTypeRepository : ILampTypeRepository
    {
        public Task<LampType?> GetByCodeAsync(LampTypeCode code, CancellationToken ct = default) => Task.FromResult<LampType?>(null);
        public Task<IReadOnlyList<LampType>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LampType>>([]);
    }

    private sealed class InMemoryMunicipioRepository : IMunicipioRepository
    {
        public Municipio SaoPaulo => _sp;

        private readonly Municipio _sp = new()
        {
            Id                          = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            IbgeCode                    = "3550308",
            Name                        = "São Paulo",
            Uf                          = "SP",
            DistribuidoraOrganizationId = Guid.NewGuid(),
        };

        public Task<Municipio?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(id == _sp.Id ? _sp : null);
        public Task<Municipio?> GetByIbgeCodeAsync(string ibgeCode, CancellationToken ct = default) =>
            Task.FromResult(string.Equals(ibgeCode, _sp.IbgeCode, StringComparison.Ordinal) ? _sp : null);
        public Task<IReadOnlyList<Municipio>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Municipio>>([_sp]);
        public Task AddAsync(Municipio municipio, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateAsync(Municipio municipio, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InMemoryLampTypeRepository : ILampTypeRepository
    {
        private static readonly IReadOnlyList<LampType> Catalog =
        [
            new LampType
            {
                Code = LampTypeCode.LD,
                Name = "LED",
                WattageOptions = [new LampWattageOption { WattageW = 50, BallastLossW = 0m }],
            },
            new LampType
            {
                Code = LampTypeCode.VS,
                Name = "Vapor de Sódio",
                WattageOptions = [new LampWattageOption { WattageW = 100, BallastLossW = 10m }],
            },
        ];

        public Task<LampType?> GetByCodeAsync(LampTypeCode code, CancellationToken ct = default) =>
            Task.FromResult(Catalog.FirstOrDefault(c => c.Code == code));
        public Task<IReadOnlyList<LampType>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult(Catalog);
    }

    private sealed class InMemoryFaturamentoRepository : IFaturamentoRepository
    {
        private readonly Dictionary<(Guid MunicipioId, string Competencia), Faturamento> _ledger = [];
        private readonly List<FaturamentoPosting> _postings = [];

        public IReadOnlyList<FaturamentoPosting> Postings => _postings;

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
            string serviceOrderId,
            Guid municipioId,
            string competencia,
            decimal kwhDeltaOrBaseline,
            FaturamentoPostingMode mode,
            DateTimeOffset postedAt,
            bool isProvisional = false,
            CancellationToken ct = default)
        {
            if (_postings.Any(p => string.Equals(p.ServiceOrderId, serviceOrderId, StringComparison.Ordinal) &&
                                   string.Equals(p.Competencia, competencia, StringComparison.Ordinal)) &&
                _ledger.TryGetValue((municipioId, competencia), out var existing))
            {
                return Task.FromResult(existing);
            }

            var rounded = IpEnergyMath.Round(kwhDeltaOrBaseline);
            if (!_ledger.TryGetValue((municipioId, competencia), out var faturamento))
            {
                faturamento = new Faturamento
                {
                    MunicipioId = municipioId,
                    Competencia = competencia,
                    KwhFaturado = rounded,
                    CreatedAt   = postedAt,
                };
                _ledger[(municipioId, competencia)] = faturamento;
            }
            else
            {
                faturamento.KwhFaturado = mode == FaturamentoPostingMode.Accumulate
                    ? IpEnergyMath.Round(faturamento.KwhFaturado + rounded)
                    : rounded;
            }

            _postings.Add(new FaturamentoPosting
            {
                ServiceOrderId     = serviceOrderId,
                MunicipioId        = municipioId,
                Competencia        = competencia,
                Mode               = mode,
                DeltaOrBaselineKwh = rounded,
                ResultingKwh       = faturamento.KwhFaturado,
                PostedAt           = postedAt,
                IsProvisional      = isProvisional,
            });

            return Task.FromResult(faturamento);
        }

        public Task<Faturamento> OverwriteManualEntryAsync(
            Guid municipioId,
            string competencia,
            decimal kwhFaturado,
            string enteredByReference,
            DateTimeOffset postedAt,
            CancellationToken ct = default)
        {
            var rounded = IpEnergyMath.Round(kwhFaturado);
            if (!_ledger.TryGetValue((municipioId, competencia), out var faturamento))
            {
                faturamento = new Faturamento
                {
                    MunicipioId = municipioId,
                    Competencia = competencia,
                    KwhFaturado = rounded,
                    CreatedAt   = postedAt,
                };
                _ledger[(municipioId, competencia)] = faturamento;
            }
            else
            {
                faturamento.KwhFaturado = rounded;
            }

            _postings.Add(new FaturamentoPosting
            {
                ServiceOrderId     = enteredByReference,
                MunicipioId        = municipioId,
                Competencia        = competencia,
                Mode               = FaturamentoPostingMode.Overwrite,
                DeltaOrBaselineKwh = rounded,
                ResultingKwh       = faturamento.KwhFaturado,
                PostedAt           = postedAt,
            });

            return Task.FromResult(faturamento);
        }

        public Task<IReadOnlyList<FaturamentoPosting>> GetPostingsByOrderAsync(string serviceOrderId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FaturamentoPosting>>(
                _postings.Where(p => string.Equals(p.ServiceOrderId, serviceOrderId, StringComparison.Ordinal)).ToList());

        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InMemoryLevantamentoRepository : ILevantamentoRepository
    {
        private readonly Dictionary<string, LevantamentoHeader> _headers = [];
        private readonly Dictionary<string, List<LevantamentoTransformerLine>> _lines = [];
        private readonly Dictionary<string, List<Levantamento24hLine>> _lines24h = [];

        public Task<LevantamentoHeader?> GetHeaderAsync(string serviceOrderId, CancellationToken ct = default) =>
            Task.FromResult(_headers.GetValueOrDefault(serviceOrderId));

        public Task AddHeaderAsync(LevantamentoHeader header, CancellationToken ct = default)
        {
            _headers[header.ServiceOrderId] = header;
            return Task.CompletedTask;
        }

        public Task MarkValidatedAsync(string serviceOrderId, CancellationToken ct = default)
        {
            _headers[serviceOrderId].IsValidated = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<LevantamentoTransformerLine>> GetTransformerLinesAsync(string serviceOrderId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LevantamentoTransformerLine>>(_lines.GetValueOrDefault(serviceOrderId) ?? []);

        public Task ReplaceTransformerLinesAsync(string serviceOrderId, IReadOnlyList<LevantamentoTransformerLine> lines, CancellationToken ct = default)
        {
            _lines[serviceOrderId] = [.. lines];
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Levantamento24hLine>> Get24hLinesAsync(string serviceOrderId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Levantamento24hLine>>(_lines24h.GetValueOrDefault(serviceOrderId) ?? []);

        public Task Replace24hLinesAsync(string serviceOrderId, IReadOnlyList<Levantamento24hLine> lines, CancellationToken ct = default)
        {
            _lines24h[serviceOrderId] = [.. lines];
            return Task.CompletedTask;
        }

        public Task<LevantamentoHeader?> GetMostRecentValidatedAsync(Guid municipioId, string beforeCompetencia, CancellationToken ct = default) =>
            Task.FromResult(_headers.Values
                .Where(h => h.MunicipioId == municipioId && h.IsValidated &&
                            string.Compare(h.Competencia, beforeCompetencia, StringComparison.Ordinal) < 0)
                .OrderByDescending(h => h.Competencia, StringComparer.Ordinal)
                .FirstOrDefault());

        public Task<LevantamentoHeader?> GetFirstValidatedAsync(Guid municipioId, CancellationToken ct = default) =>
            Task.FromResult(_headers.Values
                .Where(h => h.MunicipioId == municipioId && h.IsValidated)
                .OrderBy(h => h.Competencia, StringComparer.Ordinal)
                .FirstOrDefault());

        public Task<IReadOnlySet<string>> GetAllValidatedCodigosInstalacaoAsync(Guid municipioId, CancellationToken ct = default)
        {
            var validatedOrderIds = _headers.Values
                .Where(h => h.MunicipioId == municipioId && h.IsValidated)
                .Select(h => h.ServiceOrderId)
                .ToHashSet(StringComparer.Ordinal);

            var codigos = _lines
                .Where(kvp => validatedOrderIds.Contains(kvp.Key))
                .SelectMany(kvp => kvp.Value)
                .Select(l => l.CodigoInstalacao)
                .ToHashSet(StringComparer.Ordinal);

            return Task.FromResult<IReadOnlySet<string>>(codigos);
        }

        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InMemoryFiscalizacaoRepository : IFiscalizacaoRepository
    {
        private readonly Dictionary<string, FiscalizacaoHeader> _headers = [];
        private readonly Dictionary<string, List<FiscalizacaoLine>> _lines = [];

        public Task<FiscalizacaoHeader?> GetHeaderAsync(string serviceOrderId, CancellationToken ct = default) =>
            Task.FromResult(_headers.GetValueOrDefault(serviceOrderId));

        public Task AddHeaderAsync(FiscalizacaoHeader header, CancellationToken ct = default)
        {
            _headers[header.ServiceOrderId] = header;
            return Task.CompletedTask;
        }

        public Task MarkValidatedAsync(string serviceOrderId, CancellationToken ct = default)
        {
            _headers[serviceOrderId].IsValidated = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<FiscalizacaoLine>> GetLinesAsync(string serviceOrderId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FiscalizacaoLine>>(_lines.GetValueOrDefault(serviceOrderId) ?? []);

        public Task ReplaceLinesAsync(string serviceOrderId, IReadOnlyList<FiscalizacaoLine> lines, CancellationToken ct = default)
        {
            _lines[serviceOrderId] = [.. lines];
            return Task.CompletedTask;
        }

        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InMemoryOficioRepository : IOficioRepository
    {
        private readonly Dictionary<string, OficioHeader> _headers = [];
        private readonly Dictionary<string, List<OficioLine>> _lines = [];

        public Task<OficioHeader?> GetHeaderAsync(string serviceOrderId, CancellationToken ct = default) =>
            Task.FromResult(_headers.GetValueOrDefault(serviceOrderId));

        public Task<OficioHeader?> GetHeaderByNumeroAsync(Guid municipioId, string numeroPrefeitura, CancellationToken ct = default) =>
            Task.FromResult(_headers.Values.FirstOrDefault(h =>
                h.MunicipioId == municipioId &&
                string.Equals(h.NumeroPrefeitura, numeroPrefeitura, StringComparison.Ordinal)));

        public Task AddHeaderAsync(OficioHeader header, CancellationToken ct = default)
        {
            _headers[header.ServiceOrderId] = header;
            return Task.CompletedTask;
        }

        public Task MarkValidatedAsync(string serviceOrderId, CancellationToken ct = default)
        {
            _headers[serviceOrderId].IsValidated = true;
            return Task.CompletedTask;
        }

        public Task ClearNumeroPrefeituraAsync(string serviceOrderId, CancellationToken ct = default)
        {
            if (_headers.TryGetValue(serviceOrderId, out var header)) header.NumeroPrefeitura = null;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<OficioLine>> GetLinesAsync(string serviceOrderId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OficioLine>>(_lines.GetValueOrDefault(serviceOrderId) ?? []);

        public Task ReplaceLinesAsync(string serviceOrderId, IReadOnlyList<OficioLine> lines, CancellationToken ct = default)
        {
            _lines[serviceOrderId] = [.. lines];
            return Task.CompletedTask;
        }

        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InMemoryOrderRepository : IServiceOrderRepository
    {
        private readonly Dictionary<string, ServiceOrder> _orders = new(StringComparer.Ordinal);

        public event EventHandler<IServiceOrder>? OrderAdded;
        public event EventHandler<IServiceOrder>? OrderUpdated;
        public event EventHandler<(IServiceOrder Order, string Previous)>? OrderStatusChanged;
        public event EventHandler<string>? OrderDeleted;

        public Task<IServiceOrder?> GetByIdAsync(string id, CancellationToken ct = default) =>
            Task.FromResult(_orders.TryGetValue(id, out var o) ? (IServiceOrder?)o : null);
        public Task<IReadOnlyList<IServiceOrder>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<IServiceOrder>>([.. _orders.Values]);
        public Task<IReadOnlyList<IServiceOrder>> GetRootsAsync(CancellationToken ct = default) => GetAllAsync(ct);
        public Task<IReadOnlyList<IServiceOrder>> GetChildrenAsync(string parentId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<IServiceOrder>>([]);
        public Task<IServiceOrder?> GetParentAsync(string childId, CancellationToken ct = default) =>
            Task.FromResult<IServiceOrder?>(null);
        public Task<IReadOnlyList<IServiceOrder>> GetByStatusAsync(string status, CancellationToken ct = default) => GetAllAsync(ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByAssigneeAsync(string userId, CancellationToken ct = default) => GetAllAsync(ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByCreatorAsync(string userId, CancellationToken ct = default) => GetAllAsync(ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByOrderTypeAsync(string orderTypeId, CancellationToken ct = default) => GetAllAsync(ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByDateRangeAsync(DateTime from, DateTime toExclusive, CancellationToken ct = default) => GetAllAsync(ct);
        public Task<IReadOnlyList<IServiceOrder>> GetDispatchedToAsync(string targetId, DispatchTargetType targetType, CancellationToken ct = default) => GetAllAsync(ct);

        public Task AddAsync(IServiceOrder order, CancellationToken ct = default)
        {
            var so = (ServiceOrder)order;
            _orders[so.Id] = so;
            OrderAdded?.Invoke(this, so);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(IServiceOrder order, CancellationToken ct = default)
        {
            var so = (ServiceOrder)order;
            _orders[so.Id] = so;
            OrderUpdated?.Invoke(this, so);
            return Task.CompletedTask;
        }

        public Task AppendDispatchAsync(string orderId, OrderDispatch dispatch, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task AppendActionAsync(string orderId, OrderActionLog entry, CancellationToken ct = default)
        {
            var order = _orders[orderId];
            var prev  = order.Status;
            order.ActionLog.Add(entry);
            if (entry.ResultingStatus is not null)
            {
                order.Status    = entry.ResultingStatus;
                order.UpdatedAt = entry.PerformedAt;
                OrderStatusChanged?.Invoke(this, (order, prev));
            }
            OrderUpdated?.Invoke(this, order);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string id, CancellationToken ct = default)
        {
            if (_orders.Remove(id)) OrderDeleted?.Invoke(this, id);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Decorates a real <see cref="IServiceOrderRepository"/>, forwarding every call unchanged
    /// except <see cref="AppendActionAsync"/>, where it throws exactly once (then behaves
    /// normally) — simulating a crash between the Faturamento ledger write (which, per
    /// <c>LevantamentoCalculationService.ValidateAsync</c>'s established ordering, already
    /// committed by the time this call happens) and the ServiceOrder's own Validado transition
    /// (which this call is what actually performs, per <see cref="OrderActionLog.ResultingStatus"/>).
    /// Used by XD01-188's rollback/idempotency-safety test.
    /// </summary>
    private sealed class FaultInjectingOrderRepository(IServiceOrderRepository inner) : IServiceOrderRepository
    {
        private bool _hasThrown;

        public bool FaultArmed { get; set; }

        public Task<IServiceOrder?> GetByIdAsync(string id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetAllAsync(CancellationToken ct = default) => inner.GetAllAsync(ct);
        public Task<IReadOnlyList<IServiceOrder>> GetRootsAsync(CancellationToken ct = default) => inner.GetRootsAsync(ct);
        public Task<IReadOnlyList<IServiceOrder>> GetChildrenAsync(string parentId, CancellationToken ct = default) => inner.GetChildrenAsync(parentId, ct);
        public Task<IServiceOrder?> GetParentAsync(string childId, CancellationToken ct = default) => inner.GetParentAsync(childId, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByStatusAsync(string status, CancellationToken ct = default) => inner.GetByStatusAsync(status, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByAssigneeAsync(string userId, CancellationToken ct = default) => inner.GetByAssigneeAsync(userId, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByCreatorAsync(string userId, CancellationToken ct = default) => inner.GetByCreatorAsync(userId, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByOrderTypeAsync(string orderTypeId, CancellationToken ct = default) => inner.GetByOrderTypeAsync(orderTypeId, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByDateRangeAsync(DateTime from, DateTime toExclusive, CancellationToken ct = default) => inner.GetByDateRangeAsync(from, toExclusive, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetDispatchedToAsync(string targetId, DispatchTargetType targetType, CancellationToken ct = default) => inner.GetDispatchedToAsync(targetId, targetType, ct);

        public Task AddAsync(IServiceOrder order, CancellationToken ct = default) => inner.AddAsync(order, ct);
        public Task UpdateAsync(IServiceOrder order, CancellationToken ct = default) => inner.UpdateAsync(order, ct);
        public Task AppendDispatchAsync(string orderId, OrderDispatch dispatch, CancellationToken ct = default) => inner.AppendDispatchAsync(orderId, dispatch, ct);
        public Task DeleteAsync(string id, CancellationToken ct = default) => inner.DeleteAsync(id, ct);

        public Task AppendActionAsync(string orderId, OrderActionLog entry, CancellationToken ct = default)
        {
            if (FaultArmed && !_hasThrown && entry.Action == IpBillingActions.Validate)
            {
                _hasThrown = true;
                throw new InvalidOperationException("Simulated crash after the Faturamento ledger write, before the ServiceOrder's Validado transition.");
            }

            return inner.AppendActionAsync(orderId, entry, ct);
        }

        public event EventHandler<IServiceOrder>? OrderAdded { add => inner.OrderAdded += value; remove => inner.OrderAdded -= value; }
        public event EventHandler<IServiceOrder>? OrderUpdated { add => inner.OrderUpdated += value; remove => inner.OrderUpdated -= value; }
        public event EventHandler<(IServiceOrder Order, string Previous)>? OrderStatusChanged { add => inner.OrderStatusChanged += value; remove => inner.OrderStatusChanged -= value; }
        public event EventHandler<string>? OrderDeleted { add => inner.OrderDeleted += value; remove => inner.OrderDeleted -= value; }
    }

    /// <summary>
    /// XD01-689: a tenant-scoped repository's view of <paramref name="inner"/> — an order in <see cref="Hidden"/> belongs
    /// to another organization, so <see cref="GetByIdAsync"/> doesn't return it; everything else is forwarded unchanged.
    /// </summary>
    private sealed class HidingOrderRepository(IServiceOrderRepository inner) : IServiceOrderRepository
    {
        public HashSet<string> Hidden { get; } = new(StringComparer.Ordinal);

        public async Task<IServiceOrder?> GetByIdAsync(string id, CancellationToken ct = default) =>
            Hidden.Contains(id) ? null : await inner.GetByIdAsync(id, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetAllAsync(CancellationToken ct = default) => inner.GetAllAsync(ct);
        public Task<IReadOnlyList<IServiceOrder>> GetRootsAsync(CancellationToken ct = default) => inner.GetRootsAsync(ct);
        public Task<IReadOnlyList<IServiceOrder>> GetChildrenAsync(string parentId, CancellationToken ct = default) => inner.GetChildrenAsync(parentId, ct);
        public Task<IServiceOrder?> GetParentAsync(string childId, CancellationToken ct = default) => inner.GetParentAsync(childId, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByStatusAsync(string status, CancellationToken ct = default) => inner.GetByStatusAsync(status, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByAssigneeAsync(string userId, CancellationToken ct = default) => inner.GetByAssigneeAsync(userId, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByCreatorAsync(string userId, CancellationToken ct = default) => inner.GetByCreatorAsync(userId, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByOrderTypeAsync(string orderTypeId, CancellationToken ct = default) => inner.GetByOrderTypeAsync(orderTypeId, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetByDateRangeAsync(DateTime from, DateTime toExclusive, CancellationToken ct = default) => inner.GetByDateRangeAsync(from, toExclusive, ct);
        public Task<IReadOnlyList<IServiceOrder>> GetDispatchedToAsync(string targetId, DispatchTargetType targetType, CancellationToken ct = default) => inner.GetDispatchedToAsync(targetId, targetType, ct);
        public Task AddAsync(IServiceOrder order, CancellationToken ct = default) => inner.AddAsync(order, ct);
        public Task UpdateAsync(IServiceOrder order, CancellationToken ct = default) => inner.UpdateAsync(order, ct);
        public Task AppendDispatchAsync(string orderId, OrderDispatch dispatch, CancellationToken ct = default) => inner.AppendDispatchAsync(orderId, dispatch, ct);
        public Task AppendActionAsync(string orderId, OrderActionLog entry, CancellationToken ct = default) => inner.AppendActionAsync(orderId, entry, ct);
        public Task DeleteAsync(string id, CancellationToken ct = default) => inner.DeleteAsync(id, ct);

        public event EventHandler<IServiceOrder>? OrderAdded { add => inner.OrderAdded += value; remove => inner.OrderAdded -= value; }
        public event EventHandler<IServiceOrder>? OrderUpdated { add => inner.OrderUpdated += value; remove => inner.OrderUpdated -= value; }
        public event EventHandler<(IServiceOrder Order, string Previous)>? OrderStatusChanged { add => inner.OrderStatusChanged += value; remove => inner.OrderStatusChanged -= value; }
        public event EventHandler<string>? OrderDeleted { add => inner.OrderDeleted += value; remove => inner.OrderDeleted -= value; }
    }

    private sealed class AllowAllAuthorizationService : IGeoAuthorizationService
    {
        public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoOpDbContextFactory : IDbContextFactory<GeoAssetsDbContext>
    {
        public GeoAssetsDbContext CreateDbContext() => throw new NotSupportedException();
        public Task<GeoAssetsDbContext> CreateDbContextAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoOpGrantRepository : IOrganizationGrantRepository
    {
        public Task<OrganizationGrant?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OrganizationGrant?> FindActiveGrantByKeyAsync(OrganizationGrantKey key, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<OrganizationGrant>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<OrganizationGrant>> GetActiveGrantsAsync(Guid granteeOrganizationId, Guid resourceOrganizationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<OrganizationGrant>> GetActiveGrantsForGranteeAsync(Guid granteeOrganizationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(OrganizationGrant grant, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(OrganizationGrant grant, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<OrganizationGrantSyncEntry>> GetSyncBatchAsync(long afterSequence, int take, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>Stores no retroactive window: these routes' tests read the ledger, not the posting's window (XD01-320).</summary>
    private sealed class NoInspectionPostingWindowWriter : IInspectionPostingWindowWriter
    {
        public Task RecordRetroactiveWindowAsync(
            string serviceOrderId, string competencia, InspectionRetroactiveWindow window, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
