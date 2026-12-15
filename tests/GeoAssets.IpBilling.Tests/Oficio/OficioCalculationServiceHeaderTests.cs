using FluentAssertions;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Oficio;
using GeoAssets.IpBilling.Repositories;
using GeoAssets.IpBilling.Tests.Calculation;
using GeoAssets.IpBilling.Workflow;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.IpBilling.Tests.Oficio;

/// <summary>
/// XD01-689: <see cref="OficioCalculationService.GetHeaderAsync"/> reads the stored header of an Ofício the caller's
/// (tenant-scoped) order repository returns — never another organization's, never another order type's — and changes
/// nothing.
/// </summary>
public sealed class OficioCalculationServiceHeaderTests
{
    private static readonly Guid MunicipioId = new("8a7b6c5d-4e3f-4a1b-9c8d-7e6f5a4b3c2d");

    /// <summary>Answers only the orders seeded into it, as a tenant-scoped repository answers only the caller's.</summary>
    private sealed class RecordingOrderRepository : IServiceOrderRepository
    {
        private readonly Dictionary<string, ServiceOrder> _orders = new(StringComparer.Ordinal);

        public List<string> Reads { get; } = [];

        public int Writes { get; private set; }

        public void Seed(ServiceOrder order) => _orders[order.Id] = order;

        public Task<IServiceOrder?> GetByIdAsync(string id, CancellationToken ct = default)
        {
            Reads.Add(id);
            return Task.FromResult<IServiceOrder?>(_orders.GetValueOrDefault(id));
        }

        public Task UpdateAsync(IServiceOrder order, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task AppendActionAsync(string orderId, OrderActionLog entry, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task AppendDispatchAsync(string orderId, OrderDispatch dispatch, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task AddAsync(IServiceOrder order, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string id, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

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

        public event EventHandler<IServiceOrder>? OrderAdded { add { } remove { } }
        public event EventHandler<IServiceOrder>? OrderUpdated { add { } remove { } }
        public event EventHandler<(IServiceOrder Order, string Previous)>? OrderStatusChanged { add { } remove { } }
        public event EventHandler<string>? OrderDeleted { add { } remove { } }
    }

    /// <summary>Holds headers by order id and counts every read and write.</summary>
    private sealed class RecordingOficioRepository : IOficioRepository
    {
        private readonly Dictionary<string, OficioHeader> _headers = new(StringComparer.Ordinal);

        public List<string> HeaderReads { get; } = [];

        public int Writes { get; private set; }

        public int Saves { get; private set; }

        public void Seed(OficioHeader header) => _headers[header.ServiceOrderId] = header;

        public Task<OficioHeader?> GetHeaderAsync(string serviceOrderId, CancellationToken ct = default)
        {
            HeaderReads.Add(serviceOrderId);
            return Task.FromResult(_headers.GetValueOrDefault(serviceOrderId));
        }

        public Task<OficioHeader?> GetHeaderByNumeroAsync(Guid municipioId, string numeroPrefeitura, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task AddHeaderAsync(OficioHeader header, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task MarkValidatedAsync(string serviceOrderId, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task ClearNumeroPrefeituraAsync(string serviceOrderId, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<OficioLine>> GetLinesAsync(string serviceOrderId, CancellationToken ct = default) =>
            throw new NotSupportedException("reading the header never reads (nor calculates) the lines");

        public Task ReplaceLinesAsync(string serviceOrderId, IReadOnlyList<OficioLine> lines, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task SaveChangesAsync(CancellationToken ct = default)
        {
            Saves++;
            return Task.CompletedTask;
        }
    }

    private sealed class UnusedMunicipioRepository : IMunicipioRepository
    {
        public Task<Municipio?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Municipio?> GetByIbgeCodeAsync(string ibgeCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Municipio>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(Municipio municipio, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(Municipio municipio, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed record Sut(OficioCalculationService Service, RecordingOrderRepository Orders, RecordingOficioRepository Oficios);

    private static Sut NewSut()
    {
        var orders = new RecordingOrderRepository();
        var oficios = new RecordingOficioRepository();
        var service = new OficioCalculationService(
            orders, new UnusedMunicipioRepository(), oficios, new InspectionPostingHarness().CreatePoster(),
            new FakeDistribuidoraReader(), TimeProvider.System);
        return new Sut(service, orders, oficios);
    }

    private static ServiceOrder Order(string id, string orderTypeId = IpBillingOrderTypes.OficioId, string status = IpBillingWorkflowGraph.Carregado) => new()
    {
        Id = id,
        OrderTypeId = orderTypeId,
        Status = status,
        Attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["municipioIbgeCode"] = "2927408",
            ["competencia"] = "2026-03",
        },
    };

    private static OficioHeader Header(string orderId, string? numero = "OF-2026-689", bool validated = false) => new()
    {
        ServiceOrderId = orderId,
        MunicipioId = MunicipioId,
        Competencia = "2026-03",
        NumeroPrefeitura = numero,
        IsValidated = validated,
    };

    [Fact]
    public async Task GetHeaderAsync_AVisibleOficioWithAHeader_AnswersItsView()
    {
        var sut = NewSut();
        sut.Orders.Seed(Order("order-1"));
        sut.Oficios.Seed(Header("order-1"));

        var view = await sut.Service.GetHeaderAsync("order-1");

        view.Should().Be(new OficioHeaderView("order-1", MunicipioId, "2026-03", "OF-2026-689", IsValidated: false));
        sut.Orders.Reads.Should().Equal("order-1");
        sut.Oficios.HeaderReads.Should().Equal("order-1");
    }

    [Fact]
    public async Task GetHeaderAsync_AValidatedOficio_SaysSo()
    {
        var sut = NewSut();
        sut.Orders.Seed(Order("order-1", status: IpBillingWorkflowGraph.Validado));
        sut.Oficios.Seed(Header("order-1", validated: true));

        var view = await sut.Service.GetHeaderAsync("order-1");

        view!.IsValidated.Should().BeTrue();
        view.NumeroPrefeitura.Should().Be("OF-2026-689");
    }

    [Fact]
    public async Task GetHeaderAsync_AnOrderTheRepositoryDoesNotReturn_IsNull_AndItsHeaderIsNeverRead()
    {
        var sut = NewSut();
        // Another organization's order: its header is stored, but the tenant-scoped order repository doesn't return it.
        sut.Oficios.Seed(Header("order-of-another-organization"));

        var view = await sut.Service.GetHeaderAsync("order-of-another-organization");

        view.Should().BeNull();
        sut.Orders.Reads.Should().Equal("order-of-another-organization");
        sut.Oficios.HeaderReads.Should().BeEmpty("the order is checked first, so another organization's header is never read");
    }

    [Theory]
    [InlineData(IpBillingOrderTypes.FiscalizacaoId)]
    [InlineData(IpBillingOrderTypes.LevantamentoId)]
    [InlineData("IP-OFICIO")]
    public async Task GetHeaderAsync_AnOrderOfAnotherType_IsNull_AndNoHeaderIsRead(string orderTypeId)
    {
        var sut = NewSut();
        sut.Orders.Seed(Order("order-1", orderTypeId));
        sut.Oficios.Seed(Header("order-1"));

        var view = await sut.Service.GetHeaderAsync("order-1");

        view.Should().BeNull();
        sut.Oficios.HeaderReads.Should().BeEmpty();
    }

    [Fact]
    public async Task GetHeaderAsync_AnOficioWithoutAHeader_IsNull()
    {
        var sut = NewSut();
        sut.Orders.Seed(Order("order-1"));

        var view = await sut.Service.GetHeaderAsync("order-1");

        view.Should().BeNull();
        sut.Oficios.HeaderReads.Should().Equal("order-1");
    }

    [Fact]
    public async Task GetHeaderAsync_AHeaderWhoseNumeroWasSuperseded_AnswersNoNumero()
    {
        var sut = NewSut();
        sut.Orders.Seed(Order("order-1"));
        sut.Oficios.Seed(Header("order-1", numero: null));

        var view = await sut.Service.GetHeaderAsync("order-1");

        view.Should().NotBeNull();
        view!.NumeroPrefeitura.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetHeaderAsync_ABlankOrderId_Throws_WithoutReadingAnything(string? orderId)
    {
        var sut = NewSut();

        var act = () => sut.Service.GetHeaderAsync(orderId!);

        await act.Should().ThrowAsync<ArgumentException>();
        sut.Orders.Reads.Should().BeEmpty();
        sut.Oficios.HeaderReads.Should().BeEmpty();
    }

    [Fact]
    public async Task GetHeaderAsync_IsReadOnly_NothingIsWrittenSavedOrTransitioned()
    {
        var sut = NewSut();
        var order = Order("order-1");
        sut.Orders.Seed(order);
        sut.Oficios.Seed(Header("order-1"));

        await sut.Service.GetHeaderAsync("order-1");

        sut.Oficios.Saves.Should().Be(0);
        sut.Oficios.Writes.Should().Be(0);
        sut.Orders.Writes.Should().Be(0);
        order.Status.Should().Be(IpBillingWorkflowGraph.Carregado);
        order.ActionLog.Should().BeEmpty();
        order.Attributes.Should().NotContainKey(OficioCalculationService.AttrAgregado);
    }

    [Fact]
    public void OficioHeaderView_From_CopiesTheHeader_AndRefusesNull()
    {
        var header = Header("order-1", validated: true);

        OficioHeaderView.From(header).Should().Be(new OficioHeaderView("order-1", MunicipioId, "2026-03", "OF-2026-689", true));
        FluentActions.Invoking(() => OficioHeaderView.From(null!)).Should().Throw<ArgumentNullException>();
    }
}
