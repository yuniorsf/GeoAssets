using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Services;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Workflow.Rest;

/// <summary>
/// <see cref="IServiceOrderRepository"/> backed by a remote GeoAssets Workflow REST API
/// (see <c>GeoAssets.Server</c>'s <c>ServiceOrdersRestApiExtensions.MapServiceOrdersApi</c>).
///
/// Unlike <c>RestAssetProvider</c>, this is a direct, non-caching client: every method awaits
/// its own HTTP round trip and returns/throws exactly what the server reports. A local cache +
/// fire-and-forget writes (the asset pattern) isn't appropriate here — <see cref="IServiceOrderWriter"/>
/// is fully async and callers are documented to expect <see cref="ServiceOrderConcurrencyException"/>/
/// <see cref="KeyNotFoundException"/>/<see cref="InvalidServiceOrderTransitionException"/> to
/// propagate from writes, which a fire-and-forget model would silently swallow.
///
/// Events are raised locally after a successful write completes (there is no server push).
/// <see cref="UpdateAsync"/> and <see cref="AppendDispatchAsync"/> never fire
/// <see cref="OrderStatusChanged"/> — the actual UI only changes status through
/// <see cref="AppendActionAsync"/> (see <c>ServiceOrderDetail.razor</c>'s <c>RecordAction</c>),
/// so detecting a status change on those two paths would cost an extra round trip for an event
/// no caller observes. <see cref="AppendActionAsync"/> reads the order's status before and after
/// specifically to support this event, mirroring <c>EFServiceOrderRepository</c>'s own
/// read-before/read-after shape.
///
/// Exempt by design from <see cref="IServiceOrderRepository"/>'s transition-legality/
/// <c>ChildOrderIds</c> correctness contract (see XD01-27): both rules are the <em>server's</em>
/// responsibility, enforced by its own <c>EFServiceOrderRepository</c>-backed store — this is a
/// thin HTTP client that returns exactly what the server reports, so there is nothing for it to
/// enforce independently.
///
/// A write answered <c>409 Conflict</c> is a <see cref="ServiceOrderConcurrencyException"/> unless one of
/// <paramref name="problemMappers"/> — the verticals' translations (XD01-388) — names another exception for its problem
/// (<see cref="IWorkflowProblemMapper.ToWriteConflictException"/>).
/// </summary>
public sealed class RestServiceOrderRepository(HttpClient http, IEnumerable<IWorkflowProblemMapper>? problemMappers = null)
    : IServiceOrderRepository
{
    private static readonly JsonSerializerOptions _opts = GeoJsonSerializer.Options;

    private readonly IWorkflowProblemMapper[] _problemMappers = [.. problemMappers ?? []];

    public event EventHandler<IServiceOrder>? OrderAdded;
    public event EventHandler<IServiceOrder>? OrderUpdated;
    public event EventHandler<(IServiceOrder Order, string Previous)>? OrderStatusChanged;
    public event EventHandler<string>? OrderDeleted;

    // ── Read ──────────────────────────────────────────────────────────────────

    public async Task<IServiceOrder?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        var response = await http.GetAsync(new Uri($"service-orders/{Uri.EscapeDataString(id)}", UriKind.Relative), ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ServiceOrder>(_opts, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<IServiceOrder>> GetAllAsync(CancellationToken ct = default)
        => GetOrdersAsync("service-orders", ct);

    public Task<IReadOnlyList<IServiceOrder>> GetRootsAsync(CancellationToken ct = default)
        => GetOrdersAsync("service-orders/roots", ct);

    public Task<IReadOnlyList<IServiceOrder>> GetChildrenAsync(string parentId, CancellationToken ct = default)
        => GetOrdersAsync($"service-orders/{Uri.EscapeDataString(parentId)}/children", ct);

    public async Task<IServiceOrder?> GetParentAsync(string childId, CancellationToken ct = default)
    {
        var response = await http.GetAsync(new Uri($"service-orders/{Uri.EscapeDataString(childId)}/parent", UriKind.Relative), ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ServiceOrder>(_opts, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<IServiceOrder>> GetByStatusAsync(string status, CancellationToken ct = default)
        => GetOrdersAsync($"service-orders/by-status/{Uri.EscapeDataString(status)}", ct);

    public Task<IReadOnlyList<IServiceOrder>> GetByAssigneeAsync(string userId, CancellationToken ct = default)
        => GetOrdersAsync($"service-orders/by-assignee/{Uri.EscapeDataString(userId)}", ct);

    public Task<IReadOnlyList<IServiceOrder>> GetByCreatorAsync(string userId, CancellationToken ct = default)
        => GetOrdersAsync($"service-orders/by-creator/{Uri.EscapeDataString(userId)}", ct);

    public Task<IReadOnlyList<IServiceOrder>> GetByOrderTypeAsync(string orderTypeId, CancellationToken ct = default)
        => GetOrdersAsync($"service-orders/by-order-type/{Uri.EscapeDataString(orderTypeId)}", ct);

    public Task<IReadOnlyList<IServiceOrder>> GetByDateRangeAsync(DateTime from, DateTime toExclusive, CancellationToken ct = default)
        => GetOrdersAsync(
            $"service-orders/by-date-range?from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(toExclusive.ToString("O"))}",
            ct);

    public Task<IReadOnlyList<IServiceOrder>> GetDispatchedToAsync(
        string targetId, DispatchTargetType targetType, CancellationToken ct = default)
        => GetOrdersAsync(
            $"service-orders/dispatched-to/{Uri.EscapeDataString(targetId)}?targetType={targetType}",
            ct);

    private async Task<IReadOnlyList<IServiceOrder>> GetOrdersAsync(string path, CancellationToken ct)
        => await http.GetFromJsonAsync<ServiceOrder[]>(path, _opts, ct).ConfigureAwait(false) ?? [];

    // ── Write ─────────────────────────────────────────────────────────────────

    public async Task AddAsync(IServiceOrder order, CancellationToken ct = default)
    {
        var so = AsServiceOrder(order);
        var response = await http.PostAsJsonAsync("service-orders", so, _opts, ct).ConfigureAwait(false);
        await EnsureWriteSuccessAsync(response, so.Id).ConfigureAwait(false);

        OrderAdded?.Invoke(this, order);
    }

    public async Task UpdateAsync(IServiceOrder order, CancellationToken ct = default)
    {
        var so = AsServiceOrder(order);
        var response = await http.PutAsJsonAsync($"service-orders/{Uri.EscapeDataString(so.Id)}", so, _opts, ct).ConfigureAwait(false);
        await EnsureWriteSuccessAsync(response, so.Id).ConfigureAwait(false);

        OrderUpdated?.Invoke(this, order);
    }

    public async Task AppendDispatchAsync(string orderId, OrderDispatch dispatch, CancellationToken ct = default)
    {
        var response = await http.PostAsJsonAsync($"service-orders/{Uri.EscapeDataString(orderId)}/dispatch", dispatch, _opts, ct).ConfigureAwait(false);
        await EnsureWriteSuccessAsync(response, orderId).ConfigureAwait(false);

        var updated = await GetByIdAsync(orderId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"ServiceOrder '{orderId}' not found.");
        OrderUpdated?.Invoke(this, updated);
    }

    public async Task AppendActionAsync(string orderId, OrderActionLog entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string? previous = null;
        if (entry.ResultingStatus is not null)
        {
            var existing = await GetByIdAsync(orderId, ct).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"ServiceOrder '{orderId}' not found.");
            previous = existing.Status;
        }

        var response = await http.PostAsJsonAsync($"service-orders/{Uri.EscapeDataString(orderId)}/actions", entry, _opts, ct).ConfigureAwait(false);
        await EnsureWriteSuccessAsync(response, orderId).ConfigureAwait(false);

        var updated = await GetByIdAsync(orderId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"ServiceOrder '{orderId}' not found.");
        OrderUpdated?.Invoke(this, updated);

        if (previous is not null && !string.Equals(previous, updated.Status, StringComparison.Ordinal))
            OrderStatusChanged?.Invoke(this, (updated, previous));
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        var response = await http.DeleteAsync(new Uri($"service-orders/{Uri.EscapeDataString(id)}", UriKind.Relative), ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        OrderDeleted?.Invoke(this, id);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static ServiceOrder AsServiceOrder(IServiceOrder order) =>
        order as ServiceOrder ?? throw new ArgumentException($"Expected {nameof(ServiceOrder)}.", nameof(order));

    /// <summary>
    /// A write's <c>409 Conflict</c>: a vertical's own conflict (e.g. XD01-318's approval refused because a pole's occupancy
    /// changed after staging) is its mapper's to name (XD01-388); any other conflict is a changed order.
    /// </summary>
    private async Task<Exception> ConflictAsync(HttpResponseMessage response, string orderId)
    {
        if (_problemMappers.Length > 0
            && await WorkflowProblemTranslator.ReadAsync(response, CancellationToken.None).ConfigureAwait(false) is { } conflict)
        {
            foreach (var mapper in _problemMappers)
            {
                if (mapper.ToWriteConflictException(conflict, orderId) is { } translated)
                    return translated;
            }
        }

        return new ServiceOrderConcurrencyException(orderId);
    }

    /// <summary>The <see cref="ServiceOrderSourceException"/> a response's problem names, or null for any other answer.</summary>
    private static async Task<ServiceOrderSourceException?> SourceRefusalAsync(HttpResponseMessage response, string orderId)
    {
        var problem = await WorkflowProblemTranslator.ReadAsync(response, CancellationToken.None).ConfigureAwait(false);
        return problem?.Code is ServiceOrderSource.InvalidCode or ServiceOrderSource.UnsupportedCode or ServiceOrderSource.NotOwnedCode
            ? new ServiceOrderSourceException(orderId, problem.Code, problem.GetString("sourceTenantDomain"), problem.Detail)
            : null;
    }

    /// <summary>
    /// Translates a failed write response into the same domain exceptions
    /// <c>EFServiceOrderRepository</c>/<c>ValidatingServiceOrderRepository</c> throw server-side,
    /// so callers observe identical exception types regardless of backend. See
    /// <c>ServiceOrdersRestApiExtensions</c> for the matching response shapes.
    /// </summary>
    private async Task EnsureWriteSuccessAsync(HttpResponseMessage response, string orderId)
    {
        if (response.IsSuccessStatusCode) return;

        // XD01-522: a refused source (XD01-519) is a 400, 403 or 422 problem naming one of ServiceOrderSource's codes.
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity
            && await SourceRefusalAsync(response, orderId).ConfigureAwait(false) is { } refused)
        {
            throw refused;
        }

        switch (response.StatusCode)
        {
            case HttpStatusCode.NotFound:
                throw new KeyNotFoundException($"ServiceOrder '{orderId}' not found.");

            case HttpStatusCode.Conflict:
                throw await ConflictAsync(response, orderId).ConfigureAwait(false);

            case HttpStatusCode.BadRequest:
                var body = await response.Content.ReadFromJsonAsync<JsonElement>().ConfigureAwait(false);

                // Most 400s here are structured (Results.BadRequest(new { ... })) — the two
                // property-based shapes below. But some server-side validation failures return
                // Results.BadRequest("plain message") instead (e.g. "Invalid service order.",
                // "Unknown order type '{id}'") — a bare JSON string, not an object. TryGetProperty
                // throws on a non-object element, so that shape must be handled explicitly rather
                // than assumed away.
                if (body.ValueKind == JsonValueKind.Object)
                {
                    if (body.TryGetProperty("errors", out var errorsEl))
                    {
                        var orderTypeId = body.TryGetProperty("orderTypeId", out var idEl) ? idEl.GetString() ?? "" : "";
                        var errors = errorsEl.EnumerateArray().Select(e => e.GetString() ?? "").ToList();
                        throw new ServiceOrderAttributeValidationException(orderTypeId, errors);
                    }

                    if (body.TryGetProperty("from", out var fromEl) && body.TryGetProperty("to", out var toEl))
                        throw new InvalidServiceOrderTransitionException(fromEl.GetString() ?? "", toEl.GetString() ?? "");

                    // XD01-332: an update that stated another organization than the order's own.
                    if (body.TryGetProperty("code", out var codeEl)
                        && string.Equals(codeEl.GetString(), ServiceOrderOrganization.ChangeRefusedCode, StringComparison.Ordinal))
                    {
                        throw new ServiceOrderOrganizationException(
                            orderId,
                            body.TryGetProperty("reason", out var reasonEl) ? reasonEl.GetString() ?? "" : "");
                    }
                }
                else if (body.ValueKind == JsonValueKind.String)
                {
                    throw new InvalidOperationException(body.GetString() ?? "Bad request.");
                }

                response.EnsureSuccessStatusCode();
                break;

            default:
                response.EnsureSuccessStatusCode();
                break;
        }
    }
}
