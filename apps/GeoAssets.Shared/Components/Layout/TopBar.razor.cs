using System.Globalization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Theming;
using GeoAssets.Shared.Services;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Layout;

public partial class TopBar
{
    // Matches ProjectsMenuItem.Id — the NavMenu panel OpenProjectsPanel reveals.
    private const string ProjectsPanelId = "projects";

    [Parameter] public string UserDisplayName { get; set; } = string.Empty;
    [Parameter] public string? OrganizationName { get; set; }
    [Parameter] public IReadOnlyList<string> Roles { get; set; } = [];

    [Parameter] public EventCallback OnSignOut { get; set; }

    // The phone drawer's toggle (XD01-598): shown only below the phone breakpoint, where the sidebar is off-canvas.
    [Parameter] public bool NavigationOpen { get; set; }
    [Parameter] public EventCallback OnToggleNavigation { get; set; }

    [Inject] private TimeProvider TimeProvider { get; set; } = null!;

    private bool _userMenuOpen;
    private bool _projectMenuOpen;
    private string _projectMenuMessage = string.Empty;
    private string? _autosaveStatusMessage;
    private bool _autosaveStatusIsError;

    // The visible save status (XD01-506): the last autosave's local time, and the last autosave failure until a save succeeds.
    private string? _lastAutosaveTime;
    private string? _autosaveError;
    private bool _retrying;

    protected override void OnInitialized()
    {
        base.OnInitialized();
        ThemeService.ThemeChanged += OnThemeChanged;
        Session.DirtyChanged += OnSessionChanged;
        Session.Saved += OnSessionSaved;
        Session.CurrentChanged += OnSessionChanged;
        AutosaveService.AutosaveSucceeded += OnAutosaveSucceeded;
        AutosaveService.AutosaveFailed += OnAutosaveFailed;
        LayerScopes.EphemeralChanged += OnSessionChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => _ = InvokeAsync(StateHasChanged);
    private void OnSessionChanged(object? sender, EventArgs e) => _ = InvokeAsync(StateHasChanged);
    private void OnSessionSaved(object? sender, Project e)
    {
        _autosaveError = null;
        _ = InvokeAsync(StateHasChanged);
    }

    private Task SetTheme(ThemeMode mode) => ThemeService.SetModeAsync(mode);

    private void ToggleUserMenu() => _userMenuOpen = !_userMenuOpen;
    private void CloseUserMenu()  => _userMenuOpen = false;

    private async Task HandleSignOut()
    {
        CloseUserMenu();
        if (!await Session.RequestCloseAsync()) return;
        await OnSignOut.InvokeAsync();
    }

    // ── Project quick-access menu (XD01-146) ─────────────────────────────────

    private void ToggleProjectMenu()
    {
        _projectMenuOpen = !_projectMenuOpen;
        _projectMenuMessage = string.Empty;
    }

    private void CloseProjectMenu() => _projectMenuOpen = false;

    private async Task SaveProjectAsync()
    {
        if (Session.Current is null) return;
        try
        {
            await Session.SaveAsync();
        }
        catch (Exception ex)
        {
            _projectMenuMessage = L.GetString("projects.errorSave", ex.Message);
        }
    }

    private async Task CloseProjectAsync()
    {
        if (Session.Current is null) return;
        if (!await Session.RequestCloseAsync()) return;

        try
        {
            await Session.CloseAsync();
            _projectMenuOpen = false;
        }
        catch (Exception ex)
        {
            _projectMenuMessage = L.GetString("projects.errorClose", ex.Message);
        }
    }

    private void OpenProjectsPanel()
    {
        PanelState.Open(ProjectsPanelId);
        _projectMenuOpen = false;
    }

    // ── Autosave toggle/interval + status indicator (XD01-147) ──────────────

    private async Task OnAutosaveToggleChanged(ChangeEventArgs e) =>
        await AutosaveService.SetEnabledAsync(e.Value is true);

    private async Task OnAutosaveIntervalChanged(ChangeEventArgs e)
    {
        if (e.Value is string s && int.TryParse(s, CultureInfo.InvariantCulture, out var minutes) && minutes > 0)
            await AutosaveService.SetIntervalMinutesAsync(minutes);
    }

    private void OnAutosaveSucceeded(object? sender, DateTimeOffset timestamp)
    {
        _autosaveStatusIsError = false;
        _lastAutosaveTime = AutosaveTimeFormat.Format(timestamp, TimeProvider.LocalTimeZone, CultureInfo.CurrentCulture);
        _autosaveError = null;
        _autosaveStatusMessage = L.GetString("autosave.succeededAt", _lastAutosaveTime);
        _ = InvokeAsync(StateHasChanged);
    }

    private void OnAutosaveFailed(object? sender, Exception ex)
    {
        _autosaveStatusIsError = true;
        _autosaveStatusMessage = L.GetString("autosave.failed", ex.Message);
        _autosaveError = ex.Message;
        _ = InvokeAsync(StateHasChanged);
    }

    /// <summary>"Retry" on an autosave failure (XD01-506): saves now; a failure stays shown with its new reason.</summary>
    private async Task RetrySaveAsync()
    {
        if (Session.Current is null) return;
        _retrying = true;
        try
        {
            await Session.SaveAsync();
            _autosaveError = null;
        }
        catch (Exception ex)
        {
            _autosaveError = ex.Message;
        }
        finally
        {
            _retrying = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ThemeService.ThemeChanged -= OnThemeChanged;
            Session.DirtyChanged -= OnSessionChanged;
            Session.Saved -= OnSessionSaved;
            Session.CurrentChanged -= OnSessionChanged;
            AutosaveService.AutosaveSucceeded -= OnAutosaveSucceeded;
            AutosaveService.AutosaveFailed -= OnAutosaveFailed;
            LayerScopes.EphemeralChanged -= OnSessionChanged;
        }
        base.Dispose(disposing);
    }
}
