using GeoAssets.IpBilling.Oficio;
using GeoAssets.IpBilling.Workflow;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.IpBilling.UI.Components;

/// <summary>
/// Unlike <c>LevantamentoDetail</c>, this does not re-load its totals from a GET endpoint on
/// <see cref="OnParametersSetAsync"/> — Ofício has no memória-de-cálculo accessor, same decision
/// as Fiscalização's (XD01-183). The totals/line/swap table shown here only reflects the
/// current browser session's most recent Calculate action; re-selecting an already-calculated
/// order from the list after a page reload shows no totals until Calculate is run again (safe:
/// <see cref="IOficioCalculationService.CalculateStoredAsync"/> is an idempotent recompute while
/// already <c>Calculado</c>). Same known UX gap as Fiscalização's, not fixed here for the same
/// reason (closing it needs a new REST endpoint, out of this ticket's scope).
/// </summary>
public partial class OficioDetail
{
    [Parameter, EditorRequired] public IServiceOrder Order { get; set; } = null!;
    [Parameter] public EventCallback OnClose { get; set; }
    [Parameter] public EventCallback OnChanged { get; set; }

    [Inject] private IOficioRestClient Client { get; set; } = null!;

    private int? _totalAgregado;
    private int? _totalRetroativo;
    private List<OficioLine> _lines = [];
    private List<OficioLineSwapResult> _swaps = [];
    private OficioValidationResult? _posting;
    private bool _busy;
    private string? _error;
    private string? _loadedForOrderId;

    /// <summary>The header's número (XD01-686): read from the stored Ofício header when the order is shown and after an
    /// upload (XD01-689), and updated by each Calculate — the order itself doesn't carry it, the Ofício header does.</summary>
    private string? _numeroPrefeitura;

    protected override async Task OnParametersSetAsync()
    {
        if (string.Equals(_loadedForOrderId, Order.Id, StringComparison.Ordinal)) return;
        _loadedForOrderId = Order.Id;
        _totalAgregado = null;
        _totalRetroativo = null;
        _lines = [];
        _swaps = [];
        _posting = null;
        _numeroPrefeitura = null;
        _error = null;

        await LoadHeaderAsync();
        if (string.Equals(Order.Status, IpBillingWorkflowGraph.Validado, StringComparison.Ordinal))
        {
            await LoadPostingAsync();
        }
    }

    /// <summary>
    /// Reads the stored header's número (XD01-689). Best effort: no header (404), or a failed read, leaves the número
    /// out without an error banner — the rest of the detail doesn't depend on it. A result for an order that is no
    /// longer the one shown is dropped.
    /// </summary>
    private async Task LoadHeaderAsync()
    {
        var orderId = Order.Id;
        OficioHeaderView? header;
        try
        {
            header = await Client.GetHeaderAsync(orderId);
        }
        catch (Exception)
        {
            return;
        }

        if (!string.Equals(_loadedForOrderId, orderId, StringComparison.Ordinal)) return;
        _numeroPrefeitura = DisplayNumero(header?.NumeroPrefeitura);
    }

    private static string? DisplayNumero(string? numero) =>
        string.IsNullOrWhiteSpace(numero) ? null : IpBillingErrorText.Sanitize(numero.Trim());

    /// <summary>
    /// Re-reads what an already-<c>Validado</c> order posted (XD01-301). Validating a validated
    /// order is a pure report on the server — it never posts again and appends no action — so
    /// this is how the posted kWh and the provisional badge survive a page reload without a
    /// dedicated read endpoint.
    /// </summary>
    private async Task LoadPostingAsync()
    {
        try
        {
            var result = await Client.ValidateAsync(Order.Id, performedBy: null);
            _posting = result;
            _totalAgregado = result.TotalAgregado;
            _totalRetroativo = result.TotalRetroativo;
        }
        catch (Exception ex)
        {
            _error = IpBillingErrorText.ForException(ex, L);
        }
    }

    /// <summary>Whether <paramref name="lineId"/> was flagged as a swap ("troca") by
    /// <c>OficioLineSwapView.Compute</c> (XD01-185) in the most recently-fetched
    /// <paramref name="swaps"/> list. Extracted as a pure, testable method since this repo has
    /// no bUnit-style component-rendering test convention yet.</summary>
    public static bool IsLineSwapped(IReadOnlyList<OficioLineSwapResult> swaps, Guid lineId) =>
        swaps.Any(s => s.LineId == lineId && s.IsSwap);

    private async Task HandleUploaded()
    {
        await LoadHeaderAsync();
        await OnChanged.InvokeAsync();
    }

    private async Task HandleCalculateAsync()
    {
        _busy = true;
        _error = null;
        StateHasChanged();

        try
        {
            var result = await Client.CalculateAsync(Order.Id, performedBy: null);
            _totalAgregado = result.TotalAgregado;
            _totalRetroativo = result.TotalRetroativo;
            _lines = [.. result.Lines];
            _swaps = [.. result.Swaps];
            _numeroPrefeitura = DisplayNumero(result.NumeroPrefeitura);
            await OnChanged.InvokeAsync();
        }
        catch (Exception ex)
        {
            _error = IpBillingErrorText.ForException(ex, L);
        }
        finally
        {
            _busy = false;
            StateHasChanged();
        }
    }

    private async Task HandleValidateAsync()
    {
        _busy = true;
        _error = null;
        StateHasChanged();

        try
        {
            var result = await Client.ValidateAsync(Order.Id, performedBy: null);
            _posting = result;
            _totalAgregado = result.TotalAgregado;
            _totalRetroativo = result.TotalRetroativo;
            await OnChanged.InvokeAsync();
        }
        catch (Exception ex)
        {
            _error = IpBillingErrorText.ForException(ex, L);
        }
        finally
        {
            _busy = false;
            StateHasChanged();
        }
    }
}
