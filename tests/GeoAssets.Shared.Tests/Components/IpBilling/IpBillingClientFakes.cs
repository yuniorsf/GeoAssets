using GeoAssets.IpBilling.FaturamentoLedger;
using GeoAssets.IpBilling.Fiscalizacao;
using GeoAssets.IpBilling.Levantamento;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Oficio;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Shared.Tests.Components.IpBilling;

/// <summary>
/// XD01-686: IP-billing REST clients whose answers are set per test — a result, or the exception a server error would
/// have been turned into (a <see cref="KeyNotFoundException"/> naming the order's GUID, say).
/// </summary>
internal static class IpBillingClientFakes
{
    public const string UnusedCall = "This call was not expected.";

    internal sealed class OficioClient : IOficioRestClient
    {
        public Func<string, OficioCalculationResult> Calculate { get; set; } = _ => throw new InvalidOperationException(UnusedCall);

        public Func<string, OficioValidationResult> Validate { get; set; } = _ => throw new InvalidOperationException(UnusedCall);

        public Func<string, int> Upload { get; set; } = _ => throw new InvalidOperationException(UnusedCall);

        public Action<string> Supersede { get; set; } = _ => throw new InvalidOperationException(UnusedCall);

        /// <summary>XD01-689: the stored header's answer per order id — null (the server's 404) unless a test sets it, or
        /// throws what a failed read would have.</summary>
        public Func<string, OficioHeaderView?> Header { get; set; } = _ => null;

        /// <summary>XD01-689: when set, answers the header read instead of <see cref="Header"/> — a test completes the task
        /// it hands out, so a read can still be pending while the shown order changes.</summary>
        public Func<string, Task<OficioHeaderView?>>? PendingHeader { get; set; }

        /// <summary>The order ids whose header was read, in order.</summary>
        public List<string> HeaderReads { get; } = [];

        /// <summary>The order ids calculated, in order.</summary>
        public List<string> Calculations { get; } = [];

        public Task<ServiceOrder> CreateAsync(string municipioIbgeCode, string competencia, string? createdBy, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> UploadAsync(string orderId, string? numeroPrefeitura, Stream fileStream, string fileName, CancellationToken ct = default) =>
            Answer(() => Upload(orderId));

        public Task<OficioCalculationResult> CalculateAsync(string orderId, string? performedBy, CancellationToken ct = default)
        {
            Calculations.Add(orderId);
            return Answer(() => Calculate(orderId));
        }

        public Task<OficioValidationResult> ValidateAsync(string orderId, string? performedBy, CancellationToken ct = default) =>
            Answer(() => Validate(orderId));

        public Task SupersedeAsync(string orderId, string? performedBy, CancellationToken ct = default) =>
            Answer(() =>
            {
                Supersede(orderId);
                return true;
            });

        public Task<OficioHeaderView?> GetHeaderAsync(string orderId, CancellationToken ct = default)
        {
            HeaderReads.Add(orderId);
            return PendingHeader is { } pending ? pending(orderId) : Answer(() => Header(orderId));
        }

        private static Task<T> Answer<T>(Func<T> answer)
        {
            try
            {
                return Task.FromResult(answer());
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }
    }

    internal sealed class FiscalizacaoClient : IFiscalizacaoRestClient
    {
        public Exception? Failure { get; set; }

        public Task<ServiceOrder> CreateAsync(string municipioIbgeCode, string competencia, string? createdBy, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> UploadAsync(string orderId, Stream fileStream, string fileName, CancellationToken ct = default) =>
            Failure is null ? Task.FromResult(1) : Task.FromException<int>(Failure);

        public Task<FiscalizacaoCalculationResult> CalculateAsync(string orderId, string? performedBy, CancellationToken ct = default) =>
            Failure is null
                ? Task.FromResult(new FiscalizacaoCalculationResult(orderId, "Calculado", Guid.Empty, "2026-03", 0, 0, []))
                : Task.FromException<FiscalizacaoCalculationResult>(Failure);

        public Task<FiscalizacaoValidationResult> ValidateAsync(string orderId, string? performedBy, CancellationToken ct = default) =>
            Failure is null
                ? Task.FromResult(new FiscalizacaoValidationResult(orderId, "Validado", 0, 0))
                : Task.FromException<FiscalizacaoValidationResult>(Failure);
    }

    internal sealed class LevantamentoClient : ILevantamentoRestClient
    {
        public Exception? Failure { get; set; }

        public Task<ServiceOrder> CreateAsync(string municipioIbgeCode, string competencia, string? createdBy, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> UploadAsync(string orderId, Stream fileStream, string fileName, CancellationToken ct = default) =>
            Failure is null ? Task.FromResult(1) : Task.FromException<int>(Failure);

        public Task<LevantamentoCalculationResult> CalculateAsync(string orderId, DateOnly? asOf, string? performedBy, CancellationToken ct = default) =>
            Failure is null ? throw new NotSupportedException() : Task.FromException<LevantamentoCalculationResult>(Failure);

        public Task<LevantamentoValidationResult> ValidateAsync(string orderId, string? performedBy, CancellationToken ct = default) =>
            Failure is null ? throw new NotSupportedException() : Task.FromException<LevantamentoValidationResult>(Failure);

        public Task<LevantamentoMemoriaCalculoDto> GetMemoriaCalculoAsync(string orderId, CancellationToken ct = default) =>
            Task.FromException<LevantamentoMemoriaCalculoDto>(new KeyNotFoundException($"ServiceOrder '{orderId}' was not found."));
    }

    internal sealed class FaturamentoClient : IFaturamentoRestClient
    {
        public Func<Guid, string, decimal, FaturamentoBatchResult> Recarga { get; set; } =
            (_, _, _) => throw new InvalidOperationException(UnusedCall);

        public Task<IReadOnlyList<Faturamento>> ConsultaAsync(Guid municipioId, string? competencia, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Faturamento> ManualEntryAsync(Guid municipioId, string competencia, decimal kwhFaturado, string? performedBy, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<FaturamentoBatchResult> RecargaAsync(Guid municipioId, string competencia, decimal kwhFaturado, string? performedBy, CancellationToken ct = default)
        {
            try
            {
                return Task.FromResult(Recarga(municipioId, competencia, kwhFaturado));
            }
            catch (Exception ex)
            {
                return Task.FromException<FaturamentoBatchResult>(ex);
            }
        }

        public Task<FaturamentoBatchResult> BatchLoadAsync(IReadOnlyList<FaturamentoBatchItem> items, string? performedBy, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
