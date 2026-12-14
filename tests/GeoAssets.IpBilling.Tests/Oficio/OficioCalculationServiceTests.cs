using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Oficio;
using GeoAssets.IpBilling.Repositories;
using GeoAssets.IpBilling.Tests.Calculation;
using GeoAssets.IpBilling.Workflow;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.IpBilling.Tests.Oficio;

public class OficioCalculationServiceTests
{
    private const string IbgeCode = "3550308";
    private static readonly Guid MunicipioId = Guid.NewGuid();

    private sealed class FakeServiceOrderRepository : IServiceOrderRepository
    {
        private readonly Dictionary<string, ServiceOrder> _orders = [];
        public readonly List<OrderActionLog> AppendedActions = [];

        /// <summary>Runs before an action is recorded — lets a test observe or fail the transition.</summary>
        public Action<OrderActionLog>? OnAppend { get; set; }

        public void Seed(ServiceOrder order) => _orders[order.Id] = order;

        public Task<IServiceOrder?> GetByIdAsync(string id, CancellationToken ct = default) =>
            Task.FromResult<IServiceOrder?>(_orders.GetValueOrDefault(id));

        public Task UpdateAsync(IServiceOrder order, CancellationToken ct = default)
        {
            _orders[order.Id] = (ServiceOrder)order;
            return Task.CompletedTask;
        }

        public Task AppendActionAsync(string orderId, OrderActionLog entry, CancellationToken ct = default)
        {
            OnAppend?.Invoke(entry);
            AppendedActions.Add(entry);
            if (entry.ResultingStatus is not null) _orders[orderId].Status = entry.ResultingStatus;
            return Task.CompletedTask;
        }

        public Task AddAsync(IServiceOrder order, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetRootsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetChildrenAsync(string parentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IServiceOrder?> GetParentAsync(string childId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByStatusAsync(string status, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByAssigneeAsync(string userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByCreatorAsync(string userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByOrderTypeAsync(string orderTypeId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByDateRangeAsync(DateTime from, DateTime toExclusive, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetDispatchedToAsync(string targetId, DispatchTargetType targetType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AppendDispatchAsync(string orderId, OrderDispatch dispatch, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();

        // Explicit no-op accessors (not field-like events) — this fake doesn't support
        // subscribing to/observing these events by design; nothing in these tests needs to.
        public event EventHandler<IServiceOrder>? OrderAdded { add { } remove { } }
        public event EventHandler<IServiceOrder>? OrderUpdated { add { } remove { } }
        public event EventHandler<(IServiceOrder Order, string Previous)>? OrderStatusChanged { add { } remove { } }
        public event EventHandler<string>? OrderDeleted { add { } remove { } }
    }

    private sealed class FakeMunicipioRepository(Municipio municipio) : IMunicipioRepository
    {
        public Task<Municipio?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Municipio?>(municipio);
        public Task<Municipio?> GetByIbgeCodeAsync(string ibgeCode, CancellationToken ct = default) =>
            Task.FromResult(string.Equals(ibgeCode, municipio.IbgeCode, StringComparison.Ordinal) ? municipio : null);
        public Task<IReadOnlyList<Municipio>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Municipio>>([municipio]);
        public Task AddAsync(Municipio m, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(Municipio m, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeOficioRepository : IOficioRepository
    {
        private readonly Dictionary<string, OficioHeader> _headers = [];
        private readonly Dictionary<string, List<OficioLine>> _lines = [];

        public Task<OficioHeader?> GetHeaderAsync(string serviceOrderId, CancellationToken ct = default) =>
            Task.FromResult(_headers.GetValueOrDefault(serviceOrderId));

        public Task<OficioHeader?> GetHeaderByNumeroAsync(Guid municipioId, string numeroPrefeitura, CancellationToken ct = default) =>
            Task.FromResult(_headers.Values.FirstOrDefault(h =>
                h.MunicipioId == municipioId && string.Equals(h.NumeroPrefeitura, numeroPrefeitura, StringComparison.Ordinal)));

        public Task AddHeaderAsync(OficioHeader header, CancellationToken ct = default)
        {
            _headers[header.ServiceOrderId] = header;
            return Task.CompletedTask;
        }

        /// <summary>Makes the next <see cref="MarkValidatedAsync"/> fail once, simulating a crash.</summary>
        public bool FailNextMarkValidated { get; set; }

        public Task MarkValidatedAsync(string serviceOrderId, CancellationToken ct = default)
        {
            if (FailNextMarkValidated)
            {
                FailNextMarkValidated = false;
                throw new IOException("simulated crash while marking the header validated");
            }

            _headers[serviceOrderId].IsValidated = true;
            return Task.CompletedTask;
        }

        public Task ClearNumeroPrefeituraAsync(string serviceOrderId, CancellationToken ct = default)
        {
            _headers[serviceOrderId].NumeroPrefeitura = null;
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

    private static ServiceOrder NewOficioOrder(string id, string competencia) => new()
    {
        Id = id,
        OrderTypeId = "ip-oficio",
        Status = "Carregado",
        Attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["municipioIbgeCode"] = IbgeCode,
            ["competencia"] = competencia,
        },
    };

    private static (OficioCalculationService Service, FakeServiceOrderRepository OrderRepo, FakeOficioRepository OficioRepo) NewService()
    {
        var municipio = new Municipio { Id = MunicipioId, IbgeCode = IbgeCode, Name = "Teste", Uf = "SP", DistribuidoraOrganizationId = Guid.NewGuid() };
        var orderRepo = new FakeServiceOrderRepository();
        var oficioRepo = new FakeOficioRepository();
        var service = new OficioCalculationService(
            orderRepo, new FakeMunicipioRepository(municipio), oficioRepo, new InspectionPostingHarness().CreatePoster(), new FakeDistribuidoraReader(), TimeProvider.System);
        return (service, orderRepo, oficioRepo);
    }

    [Fact]
    public async Task UploadAsync_PersistsLinesWithoutComputingTotals()
    {
        var (service, orderRepo, oficioRepo) = NewService();
        orderRepo.Seed(NewOficioOrder("order-1", "2027-01"));

        var count = await service.UploadAsync("order-1", "OF-001",
        [
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 10),
        ]);

        count.Should().Be(1);
        var lines = await oficioRepo.GetLinesAsync("order-1");
        lines.Should().ContainSingle();
        lines[0].Agregado.Should().Be(0, "UploadAsync must not compute totals — CalculateAsync does");
    }

    [Fact]
    public async Task UploadAsync_NullNumero_NeverTriggersDuplicateGuard()
    {
        var (service, orderRepo, _) = NewService();
        orderRepo.Seed(NewOficioOrder("order-1", "2027-01"));
        orderRepo.Seed(NewOficioOrder("order-2", "2027-01"));

        await service.UploadAsync("order-1", null, [new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 1)]);
        var act = async () => await service.UploadAsync("order-2", null, [new OficioWorkbookRow("INST-002", OficioOperationGroup.Inclusao, 1)]);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task UploadAsync_DuplicateNumeroInSameMunicipio_DifferentOrder_Throws()
    {
        var (service, orderRepo, _) = NewService();
        orderRepo.Seed(NewOficioOrder("order-1", "2027-01"));
        orderRepo.Seed(NewOficioOrder("order-2", "2027-01"));
        await service.UploadAsync("order-1", "OF-001", [new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 1)]);

        var act = async () => await service.UploadAsync("order-2", "OF-001", [new OficioWorkbookRow("INST-002", OficioOperationGroup.Inclusao, 1)]);

        var ex = await act.Should().ThrowAsync<DuplicateOficioNumeroException>();
        ex.Which.NumeroPrefeitura.Should().Be("OF-001");
        ex.Which.ExistingServiceOrderId.Should().Be("order-1");
    }

    [Fact]
    public async Task UploadAsync_DuplicateNumero_NamesTheMunicipioAndTheExistingOrder_WithoutRawIdsInItsMessage()
    {
        var (service, orderRepo, _) = NewService();
        var first = NewOficioOrder("order-1", "2027-01");
        first.Title = "Ofício de janeiro";
        orderRepo.Seed(first);
        orderRepo.Seed(NewOficioOrder("order-2", "2027-01"));
        await service.UploadAsync("order-1", "OF-683", [new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 1)]);

        var act = async () => await service.UploadAsync("order-2", "OF-683", [new OficioWorkbookRow("INST-002", OficioOperationGroup.Inclusao, 1)]);

        var ex = (await act.Should().ThrowAsync<DuplicateOficioNumeroException>()).Which;
        ex.MunicipioName.Should().Be("Teste");
        ex.ExistingOrderTitle.Should().Be("Ofício de janeiro");
        ex.MunicipioId.Should().Be(MunicipioId, "the structured fields stay");
        ex.NumeroPrefeitura.Should().Be("OF-683");
        ex.ExistingServiceOrderId.Should().Be("order-1");
        ex.Message.Should().Contain("Teste").And.Contain("Ofício de janeiro").And.Contain("OF-683");
        ex.Message.Should().NotContain(MunicipioId.ToString()).And.NotContain("'order-1'");
    }

    [Fact]
    public async Task UploadAsync_DuplicateNumero_AnExistingOrderWithoutATitle_FallsBackToItsIdInTheMessage()
    {
        var (service, orderRepo, _) = NewService();
        orderRepo.Seed(NewOficioOrder("order-1", "2027-01"));
        orderRepo.Seed(NewOficioOrder("order-2", "2027-01"));
        await service.UploadAsync("order-1", "OF-683", [new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 1)]);

        var act = async () => await service.UploadAsync("order-2", "OF-683", [new OficioWorkbookRow("INST-002", OficioOperationGroup.Inclusao, 1)]);

        var ex = (await act.Should().ThrowAsync<DuplicateOficioNumeroException>()).Which;
        ex.ExistingOrderTitle.Should().BeNull();
        ex.MunicipioName.Should().Be("Teste");
        ex.Message.Should().Contain("order-1").And.Contain("Teste");
        ex.Message.Should().NotContain(MunicipioId.ToString());
    }

    [Fact]
    public void DuplicateOficioNumeroException_WithoutNames_KeepsTheIdBearingMessage()
    {
        var municipioId = Guid.NewGuid();

        var ex = new DuplicateOficioNumeroException(municipioId, "OF-1", "order-9");

        ex.MunicipioName.Should().BeNull();
        ex.ExistingOrderTitle.Should().BeNull();
        ex.Message.Should().Contain(municipioId.ToString()).And.Contain("order-9").And.Contain("OF-1");
    }

    [Fact]
    public async Task UploadAsync_SameOrderReuploadingSameNumero_DoesNotThrow()
    {
        var (service, orderRepo, _) = NewService();
        orderRepo.Seed(NewOficioOrder("order-1", "2027-01"));
        await service.UploadAsync("order-1", "OF-001", [new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 1)]);

        var act = async () => await service.UploadAsync("order-1", "OF-001", [new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 2)]);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task SupersedeAsync_ReleasesNumero_AllowingAnotherOrderToClaimIt()
    {
        var (service, orderRepo, oficioRepo) = NewService();
        orderRepo.Seed(NewOficioOrder("order-1", "2027-01"));
        orderRepo.Seed(NewOficioOrder("order-2", "2027-01"));
        await service.UploadAsync("order-1", "OF-001", [new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 1)]);

        await service.SupersedeAsync("order-1");
        await service.UploadAsync("order-2", "OF-001", [new OficioWorkbookRow("INST-002", OficioOperationGroup.Inclusao, 1)]);

        (await oficioRepo.GetHeaderAsync("order-1"))!.NumeroPrefeitura.Should().BeNull();
        (await oficioRepo.GetHeaderAsync("order-2"))!.NumeroPrefeitura.Should().Be("OF-001");
    }

    [Fact]
    public async Task SupersedeAsync_LogsAnExplicitActionAgainstTheExistingOrder()
    {
        var (service, orderRepo, _) = NewService();
        orderRepo.Seed(NewOficioOrder("order-1", "2027-01"));
        await service.UploadAsync("order-1", "OF-001", [new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 1)]);

        await service.SupersedeAsync("order-1", performedBy: "alice");

        orderRepo.AppendedActions.Should().ContainSingle(a =>
            a.PerformedBy == "alice" && a.Comment != null && a.Comment.Contains("OF-001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SupersedeAsync_NoNumeroToSupersede_Throws()
    {
        var (service, orderRepo, _) = NewService();
        orderRepo.Seed(NewOficioOrder("order-1", "2027-01"));
        await service.UploadAsync("order-1", null, [new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 1)]);

        var act = async () => await service.SupersedeAsync("order-1");

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task CalculateAsync_AllFourGroupsPresent_ComputesTotalsAndTransitionsToCalculado()
    {
        var (service, orderRepo, _) = NewService();
        var order = NewOficioOrder("order-1", "2027-01");
        orderRepo.Seed(order);

        var rows = new[]
        {
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 10),
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Retirada, 8),
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Novos24hIrregulares, 4),
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Regularizacao24h, 3),
        };

        var result = await service.CalculateAsync("order-1", rows);

        result.Status.Should().Be("Calculado");
        result.TotalAgregado.Should().Be(3);
        result.Lines.Should().ContainSingle();
        result.Swaps.Should().ContainSingle(s => s.IsSwap, "this line carries both inclusão and retirada");
        order.Status.Should().Be("Calculado");
    }

    [Fact]
    public async Task CalculateAsync_LineWithInclusaoAndRetirada_SwapFlagged()
    {
        var (service, orderRepo, _) = NewService();
        orderRepo.Seed(NewOficioOrder("order-1", "2027-01"));

        var rows = new[]
        {
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 1),
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Retirada, 1),
        };

        var result = await service.CalculateAsync("order-1", rows);

        result.Swaps.Should().ContainSingle(s => s.IsSwap);
    }

    [Fact]
    public async Task CalculateAsync_NegativeAgregadoAcrossMultipleLines_SumsCorrectly_NotClamped()
    {
        var (service, orderRepo, _) = NewService();
        orderRepo.Seed(NewOficioOrder("order-1", "2027-01"));

        var rows = new[]
        {
            // INST-001: Agregado = 2 - 20 = -18.
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 2),
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Retirada, 20),
            // INST-002: Agregado = 5.
            new OficioWorkbookRow("INST-002", OficioOperationGroup.Inclusao, 5),
        };

        var result = await service.CalculateAsync("order-1", rows);

        result.TotalAgregado.Should().Be(-13);
    }

    [Fact]
    public async Task CalculateStoredAsync_RederivesRowsFromPersistedLines()
    {
        var (service, orderRepo, _) = NewService();
        orderRepo.Seed(NewOficioOrder("order-1", "2027-01"));
        await service.UploadAsync("order-1", "OF-001",
        [
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 10),
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Retirada, 4),
        ]);

        var result = await service.CalculateStoredAsync("order-1");

        result.TotalAgregado.Should().Be(6);
    }

    [Fact]
    public async Task ValidateAsync_MarksHeaderValidated_AndTransitionsOrder()
    {
        var (service, orderRepo, oficioRepo) = NewService();
        var order = NewOficioOrder("order-1", "2027-01");
        orderRepo.Seed(order);
        await service.CalculateAsync("order-1", [new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 10)]);

        var result = await service.ValidateAsync("order-1");

        result.Status.Should().Be("Validado");
        result.TotalAgregado.Should().Be(10);
        order.Status.Should().Be("Validado");
        (await oficioRepo.GetHeaderAsync("order-1"))!.IsValidated.Should().BeTrue();
    }

    [Fact]
    public Task CalculateAsync_WrongStatus_Throws()
    {
        var (service, orderRepo, _) = NewService();
        var order = NewOficioOrder("order-1", "2027-01");
        order.Status = "Validado";
        orderRepo.Seed(order);

        var act = () => service.CalculateAsync("order-1", []);

        return act.Should().ThrowAsync<InvalidServiceOrderTransitionException>();
    }

    // ── XD01-301: Validate posts the points→kWh delta to the Faturamento ledger ──────────
    // Each test names the contract's guard/branch ID (VAL-*). They run the real
    // InspectionLedgerPoster + FaturamentoLedgerService over in-memory repositories.

    private static readonly DateTimeOffset ValidatedAt = new(2027, 2, 3, 10, 0, 0, TimeSpan.Zero);

    // 2027-01 has 31 days; the standard chart bills VS 100 W at 117 W.
    // 10 × 117 × 11.8667 × 31 ÷ 1000 = 430.4052.
    private const decimal TenPointsJanuaryKwh = 430.4052m;

    private sealed record Sut(
        OficioCalculationService Service,
        FakeServiceOrderRepository OrderRepo,
        FakeOficioRepository OficioRepo,
        InspectionPostingHarness Posting,
        Municipio Municipio);

    private static Sut NewSut()
    {
        var municipio = new Municipio { Id = MunicipioId, IbgeCode = IbgeCode, Name = "Teste", Uf = "SP", DistribuidoraOrganizationId = Guid.NewGuid() };
        var orderRepo = new FakeServiceOrderRepository();
        var oficioRepo = new FakeOficioRepository();
        var posting = new InspectionPostingHarness();
        var service = new OficioCalculationService(
            orderRepo, new FakeMunicipioRepository(municipio), oficioRepo, posting.CreatePoster(), posting.Distribuidoras, new FixedTimeProvider(ValidatedAt));
        return new Sut(service, orderRepo, oficioRepo, posting, municipio);
    }

    private static async Task<ServiceOrder> SeedCalculatedAsync(Sut sut, params OficioWorkbookRow[] rows)
    {
        var order = NewOficioOrder("order-1", "2027-01");
        sut.OrderRepo.Seed(order);
        await sut.Service.CalculateAsync("order-1", rows);
        sut.OrderRepo.AppendedActions.Clear();
        return order;
    }

    private static OficioWorkbookRow ExactRow(int count = 10) =>
        new("INST-001", OficioOperationGroup.Inclusao, count, LampTypeCode.VS, 100);

    private static OficioWorkbookRow LamplessRow(int count = 10) =>
        new("INST-001", OficioOperationGroup.Inclusao, count);

    [Fact]
    public async Task ValidateAsync_VAL_B1_ExactLines_PostsToLedger_ThenValidates_AndLogsTheExactConversion()
    {
        var sut = NewSut();
        var order = await SeedCalculatedAsync(sut, ExactRow());

        var result = await sut.Service.ValidateAsync("order-1", "ana");

        result.Status.Should().Be("Validado");
        result.DeltaKwh.Should().Be(TenPointsJanuaryKwh);
        result.IsProvisional.Should().BeFalse();
        result.ExactPoints.Should().Be(10);
        result.ProvisionalPoints.Should().Be(0);
        result.Faturamento.Should().NotBeNull();
        result.Faturamento!.KwhFaturado.Should().Be(TenPointsJanuaryKwh);
        result.Faturamento.MunicipioId.Should().Be(MunicipioId);
        result.Faturamento.Competencia.Should().Be("2027-01");

        var posting = sut.Posting.Faturamentos.Postings.Should().ContainSingle().Which;
        posting.Mode.Should().Be(FaturamentoPostingMode.Accumulate);
        posting.IsProvisional.Should().BeFalse();
        posting.PostedAt.Should().Be(ValidatedAt);
        sut.Posting.Faturamentos.SaveCalls.Should().Be(1);

        order.Status.Should().Be("Validado");
        (await sut.OficioRepo.GetHeaderAsync("order-1"))!.IsValidated.Should().BeTrue();
        var action = sut.OrderRepo.AppendedActions.Should().ContainSingle().Which;
        action.Action.Should().Be(IpBillingActions.Validate);
        action.PerformedBy.Should().Be("ana");
        action.ResultingStatus.Should().Be("Validado");
        action.Comment.Should().Contain("Validated Ofício (Agregado=10, Retroativo=10)")
            .And.Contain("posted (Accumulate) 430.4052 kWh to Faturamento 2027-01 — exact conversion from lamp detail");
    }

    [Fact]
    public async Task ValidateAsync_VAL_B1_LedgerIsWrittenBeforeTheOrderTransitions()
    {
        var sut = NewSut();
        await SeedCalculatedAsync(sut, ExactRow());
        var postingsSeenAtTransition = -1;
        sut.OrderRepo.OnAppend = _ => postingsSeenAtTransition = sut.Posting.Faturamentos.SaveCalls;

        await sut.Service.ValidateAsync("order-1");

        postingsSeenAtTransition.Should().Be(1, "the ledger posting is saved before the order is transitioned");
    }

    [Fact]
    public async Task ValidateAsync_VAL_B2_LamplessPoints_PostProvisionally_AndSayItLoudly()
    {
        var sut = NewSut();
        await SeedCalculatedAsync(sut, LamplessRow());

        var result = await sut.Service.ValidateAsync("order-1");

        // The only standard-chart row bills 117 W, so the mean watts-per-point is 117 W too.
        result.DeltaKwh.Should().Be(TenPointsJanuaryKwh);
        result.IsProvisional.Should().BeTrue();
        result.ProvisionalPoints.Should().Be(10);
        result.ExactPoints.Should().Be(0);
        sut.Posting.Faturamentos.Postings.Should().ContainSingle().Which.IsProvisional.Should().BeTrue();
        sut.OrderRepo.AppendedActions.Should().ContainSingle().Which.Comment.Should()
            .Contain("PROVISIONAL conversion — 10 point(s) without lamp detail")
            .And.Contain("pending recalculation");
    }

    [Fact]
    public async Task ValidateAsync_VAL_B3_CrashAfterLedgerWriteBeforeOrderTransition_IsSafeToRetry()
    {
        var sut = NewSut();
        var order = await SeedCalculatedAsync(sut, ExactRow());
        sut.OrderRepo.OnAppend = _ => throw new IOException("simulated crash while transitioning the order");

        await sut.Service.Invoking(s => s.ValidateAsync("order-1")).Should().ThrowAsync<IOException>();

        order.Status.Should().Be("Calculado", "the transition never happened");
        sut.Posting.Faturamentos.Postings.Should().ContainSingle("the ledger write already committed");

        sut.OrderRepo.OnAppend = null;
        var retry = await sut.Service.ValidateAsync("order-1");

        retry.Status.Should().Be("Validado");
        retry.DeltaKwh.Should().Be(TenPointsJanuaryKwh);
        retry.Faturamento!.KwhFaturado.Should().Be(TenPointsJanuaryKwh, "the retry must not accumulate the delta twice");
        sut.Posting.Faturamentos.Postings.Should().ContainSingle();
        sut.Posting.Faturamentos.SaveCalls.Should().Be(1, "the retry found the existing posting and wrote nothing");
        order.Status.Should().Be("Validado");
    }

    [Fact]
    public async Task ValidateAsync_VAL_B3_CrashWhileMarkingTheHeaderValidated_IsSafeToRetry()
    {
        var sut = NewSut();
        var order = await SeedCalculatedAsync(sut, LamplessRow());
        sut.OficioRepo.FailNextMarkValidated = true;

        await sut.Service.Invoking(s => s.ValidateAsync("order-1")).Should().ThrowAsync<IOException>();
        var retry = await sut.Service.ValidateAsync("order-1");

        retry.IsProvisional.Should().BeTrue("the stored marker is reused on the retry");
        retry.Faturamento!.KwhFaturado.Should().Be(TenPointsJanuaryKwh);
        sut.Posting.Faturamentos.Postings.Should().ContainSingle();
        order.Status.Should().Be("Validado");
    }

    [Fact]
    public async Task ValidateAsync_VAL_B4_AlreadyValidado_ReportsTheExistingPosting_WithoutPostingOrLogging()
    {
        var sut = NewSut();
        await SeedCalculatedAsync(sut, LamplessRow());
        var first = await sut.Service.ValidateAsync("order-1");
        sut.OrderRepo.AppendedActions.Clear();
        var postCalls = sut.Posting.Faturamentos.PostCalls;

        var again = await sut.Service.ValidateAsync("order-1");

        again.Should().BeEquivalentTo(first);
        again.Faturamento.Should().NotBeNull();
        sut.Posting.Faturamentos.PostCalls.Should().Be(postCalls, "PostAsync is never called for a Validado order");
        sut.Posting.Faturamentos.Postings.Should().ContainSingle();
        sut.OrderRepo.AppendedActions.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidateAsync_VAL_B4_ValidadoOrderFromBeforeKwhPosting_HasNoFaturamento()
    {
        var sut = NewSut();
        var order = await SeedCalculatedAsync(sut, ExactRow());
        order.Status = "Validado"; // validated before XD01-301: transitioned, but nothing was ever posted

        var result = await sut.Service.ValidateAsync("order-1");

        result.Status.Should().Be("Validado");
        result.TotalAgregado.Should().Be(10);
        result.Faturamento.Should().BeNull();
        result.DeltaKwh.Should().Be(0m);
        result.IsProvisional.Should().BeFalse();
        sut.Posting.Faturamentos.Postings.Should().BeEmpty();
        sut.Posting.Faturamentos.PostCalls.Should().Be(0);
        sut.OrderRepo.AppendedActions.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidateAsync_VAL_B5_LampInNoChart_Throws_AndLeavesOrderHeaderAndLedgerUntouched()
    {
        var sut = NewSut();
        var order = await SeedCalculatedAsync(
            sut, new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 10, LampTypeCode.MV, 400));

        var act = () => sut.Service.ValidateAsync("order-1");

        var ex = (await act.Should().ThrowAsync<InspectionLampNotInChartException>()).Which;
        ex.Code.Should().Be(LampTypeCode.MV);
        ex.WattageW.Should().Be(400);
        order.Status.Should().Be("Calculado");
        (await sut.OficioRepo.GetHeaderAsync("order-1"))!.IsValidated.Should().BeFalse();
        sut.Posting.Faturamentos.Postings.Should().BeEmpty();
        sut.Posting.Faturamentos.SaveCalls.Should().Be(0);
        sut.OrderRepo.AppendedActions.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidateAsync_VAL_B6_MunicipioMissing_ThrowsKeyNotFound()
    {
        var sut = NewSut();
        var order = await SeedCalculatedAsync(sut, ExactRow());
        order.Attributes["municipioIbgeCode"] = "9999999";

        await sut.Service.Invoking(s => s.ValidateAsync("order-1"))
            .Should().ThrowAsync<KeyNotFoundException>().WithMessage("*9999999*");
        sut.Posting.Faturamentos.Postings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("municipioIbgeCode", null)]
    [InlineData("municipioIbgeCode", "  ")]
    [InlineData("competencia", null)]
    [InlineData("competencia", "2027-13")]
    [InlineData("competencia", "janeiro")]
    public async Task ValidateAsync_VAL_B6_MissingOrInvalidBillingAttribute_ThrowsInvalidOperation(string attribute, string? value)
    {
        var sut = NewSut();
        var order = await SeedCalculatedAsync(sut, ExactRow());
        if (value is null) order.Attributes.Remove(attribute);
        else order.Attributes[attribute] = value;

        await sut.Service.Invoking(s => s.ValidateAsync("order-1"))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage($"*{attribute}*");
        order.Status.Should().Be("Calculado");
        sut.Posting.Faturamentos.Postings.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidateAsync_VAL_B7_WrongStatus_ThrowsInvalidTransition()
    {
        var sut = NewSut();
        sut.OrderRepo.Seed(NewOficioOrder("order-1", "2027-01")); // still Carregado

        await sut.Service.Invoking(s => s.ValidateAsync("order-1"))
            .Should().ThrowAsync<InvalidServiceOrderTransitionException>();
        sut.Posting.Faturamentos.Postings.Should().BeEmpty();
    }

    [Theory]
    [InlineData(OficioCalculationService.AttrAgregado)]
    [InlineData(OficioCalculationService.AttrRetroativo)]
    public async Task ValidateAsync_VAL_B7_MissingCalculatedTotals_ThrowsInvalidOperation(string attribute)
    {
        var sut = NewSut();
        var order = await SeedCalculatedAsync(sut, ExactRow());
        order.Attributes.Remove(attribute);

        await sut.Service.Invoking(s => s.ValidateAsync("order-1"))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*missing a calculated*");
        sut.Posting.Faturamentos.Postings.Should().BeEmpty();
    }

    [Fact]
    public Task ValidateAsync_UnknownOrder_ThrowsKeyNotFound()
    {
        var sut = NewSut();

        return sut.Service.Invoking(s => s.ValidateAsync("nope")).Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task ValidateAsync_InconsistentStoredLine_ThrowsInvalidOperation_AndPostsNothing()
    {
        var sut = NewSut();
        var order = await SeedCalculatedAsync(sut, ExactRow());
        var line = (await sut.OficioRepo.GetLinesAsync("order-1")).Single();
        line.LampDetails[0].Quantity = 11; // more lamps than the group counts (MAP-G2)

        await sut.Service.Invoking(s => s.ValidateAsync("order-1"))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*INST-001*");
        order.Status.Should().Be("Calculado");
        sut.Posting.Faturamentos.Postings.Should().BeEmpty();
    }

    [Fact]
    public async Task CalculateStoredAsync_VAL_B8_PreservesLampDetailsThroughRecalculation()
    {
        var sut = NewSut();
        sut.OrderRepo.Seed(NewOficioOrder("order-1", "2027-01"));
        await sut.Service.UploadAsync("order-1", "OF-001",
        [
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 6, LampTypeCode.VS, 100),
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Inclusao, 4),
            new OficioWorkbookRow("INST-001", OficioOperationGroup.Retirada, 3, LampTypeCode.LD, 60),
        ]);

        var first = await sut.Service.CalculateStoredAsync("order-1");
        var second = await sut.Service.CalculateStoredAsync("order-1"); // recompute while already Calculado

        first.TotalAgregado.Should().Be(7);
        second.TotalAgregado.Should().Be(7);
        var stored = (await sut.OficioRepo.GetLinesAsync("order-1")).Single();
        stored.LampDetails.Select(l => (l.OperationGroup, l.Code, l.WattageW, l.Quantity)).Should().Equal(
            (OficioOperationGroup.Inclusao, LampTypeCode.VS, 100, 6),
            (OficioOperationGroup.Retirada, LampTypeCode.LD, 60, 3));
        stored.LampDetails.Should().OnlyContain(l => l.LineId == stored.Id);
        OficioKwhEntryMapper.CountWithoutLampDetail(stored, OficioOperationGroup.Inclusao).Should().Be(4);
    }

    // ── XD01-320: lamp detail required from a Distribuidora's competência; window stored ──

    private static Distribuidora RequireLampDetail(Sut sut, string requiredFrom)
    {
        var distribuidora = new Distribuidora { OrganizationId = Guid.NewGuid(), Name = "D", LampDetailRequiredFrom = requiredFrom };
        sut.Posting.Distribuidoras.With(distribuidora);
        sut.Municipio.DistribuidoraId = distribuidora.Id;
        return distribuidora;
    }

    [Fact]
    public async Task UploadAsync_XD01_320_LamplessRowsFromTheRequiredCompetencia_AreRefused_AndNothingIsStored()
    {
        var sut = NewSut();
        sut.OrderRepo.Seed(NewOficioOrder("order-1", "2027-01"));
        RequireLampDetail(sut, "2027-01");

        var act = () => sut.Service.UploadAsync("order-1", null, [ExactRow(), LamplessRow()]);

        var ex = (await act.Should().ThrowAsync<InspectionLampDetailRequiredException>()).Which;
        ex.RequiredFrom.Should().Be("2027-01");
        ex.Missing.Should().Equal(new InspectionLampDetailMissing(3, "INST-001", "Inclusao"));
        (await sut.OficioRepo.GetLinesAsync("order-1")).Should().BeEmpty();
    }

    [Fact]
    public async Task UploadAsync_XD01_320_BeforeTheRequiredCompetencia_AcceptsLamplessRows()
    {
        var sut = NewSut();
        sut.OrderRepo.Seed(NewOficioOrder("order-1", "2027-01"));
        RequireLampDetail(sut, "2027-02");

        var count = await sut.Service.UploadAsync("order-1", null, [LamplessRow()]);

        count.Should().Be(1);
    }

    [Fact]
    public async Task ValidateAsync_XD01_320_LamplessLinesFromTheRequiredCompetencia_AreRefused_AndNothingIsPosted()
    {
        var sut = NewSut();
        var order = await SeedCalculatedAsync(sut, LamplessRow());
        RequireLampDetail(sut, "2026-06");

        var act = () => sut.Service.ValidateAsync("order-1");

        var ex = (await act.Should().ThrowAsync<InspectionLampDetailRequiredException>()).Which;
        ex.Competencia.Should().Be("2027-01");
        ex.Missing.Should().Equal(new InspectionLampDetailMissing(null, "INST-001", "Inclusao"));
        order.Status.Should().Be("Calculado");
        sut.Posting.Faturamentos.Postings.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidateAsync_XD01_320_ExactLinesFromTheRequiredCompetencia_PostAndStoreTheWindow()
    {
        var sut = NewSut();
        await SeedCalculatedAsync(sut, ExactRow());
        RequireLampDetail(sut, "2027-01");
        sut.Posting.Levantamentos.WithValidated(MunicipioId, "2026-11");

        var result = await sut.Service.ValidateAsync("order-1");

        result.Status.Should().Be("Validado");
        var posting = sut.Posting.Faturamentos.Postings.Should().ContainSingle().Which;
        posting.RetroactiveDays.Should().Be(61);
        posting.RetroactiveAnchorCompetencia.Should().Be("2026-11");
    }

    [Fact]
    public async Task ValidateAsync_XD01_320_AlreadyValidado_IsNotCheckedAgain()
    {
        var sut = NewSut();
        await SeedCalculatedAsync(sut, LamplessRow());
        await sut.Service.ValidateAsync("order-1");
        RequireLampDetail(sut, "2027-01");

        var again = await sut.Service.ValidateAsync("order-1");

        again.Status.Should().Be("Validado");
        sut.Posting.Faturamentos.Postings.Should().ContainSingle().Which.RetroactiveDays.Should().Be(0);
    }
}
