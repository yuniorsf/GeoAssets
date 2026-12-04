using GeoAssets.Shared.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Shared.Components.ServiceOrders;

/// <summary>
/// Where service orders are offered (XD01-568): asks the host to load the server's order types if an earlier load failed
/// (<see cref="IOrderTypeCatalogState.EnsureLoadedAsync"/>), and while they are unavailable says that only the built-in
/// order types are offered — or, when only some sources failed, names those whose types are missing (XD01-578) — with a
/// retry button. Renders nothing in a host without an <see cref="IOrderTypeCatalogState"/>.
/// </summary>
public partial class OrderTypeCatalogNotice
{
    [Inject] private IServiceProvider ServiceProvider { get; set; } = null!;

    /// <summary>Raised when the server's order types have been loaded after this notice appeared, so the page offers them.</summary>
    [Parameter] public EventCallback OnLoaded { get; set; }

    private readonly CancellationTokenSource _lifetime = new();
    private IOrderTypeCatalogState? _state;
    private bool _loading;

    protected override async Task OnInitializedAsync()
    {
        _state = ServiceProvider.GetService<IOrderTypeCatalogState>();
        if (_state is null) return;

        _state.StatusChanged += OnStatusChanged;
        await LoadAsync();
    }

    private Task RetryAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        if (_state is null || _loading) return;

        _loading = true;
        try
        {
            await _state.EnsureLoadedAsync(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // The page closed.
        }
        finally
        {
            _loading = false;
        }
    }

    private void OnStatusChanged() => _ = InvokeAsync(StatusChangedAsync);

    private async Task StatusChangedAsync()
    {
        StateHasChanged();
        if (_state?.Status == OrderTypeCatalogStatus.Loaded) await OnLoaded.InvokeAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_state is not null) _state.StatusChanged -= OnStatusChanged;
            _lifetime.Cancel();
            _lifetime.Dispose();
        }

        base.Dispose(disposing);
    }
}
