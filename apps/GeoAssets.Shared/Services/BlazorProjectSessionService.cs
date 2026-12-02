using System.Text.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Interfaces;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Services;

/// <summary>
/// Default <see cref="IProjectSessionService"/> — see that interface for the full contract
/// (XD01-142).
/// </summary>
public sealed class BlazorProjectSessionService : IProjectSessionService, IDisposable
{
    private static readonly JsonSerializerOptions DiffOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IProjectClient _client;
    private readonly IProviderPool _pool;
    private readonly ProviderPluginRegistry _registry;
    private readonly IServiceProvider _services;
    private readonly IMapInterop _mapInterop;
    private readonly ICurrentMapContext _mapContext;
    private readonly IGeoAuthorizationService _authService;
    private readonly ILogger<BlazorProjectSessionService> _logger;

    private Project? _rawBaseline;
    private Project? _liveRaw;
    private Project? _parent;

    // XD01-515: every open, discard and close takes the next generation; one whose generation is no longer the
    // latest was superseded (e.g. MainLayout's fire-and-forget default open overtaken by the boot dialog's) and
    // stops at its next await, so its late reconnects never land in the newer Project's pool.
    private int _generation;

    public BlazorProjectSessionService(
        IProjectClient client, IProviderPool pool, ProviderPluginRegistry registry,
        IServiceProvider services, IMapInterop mapInterop, ICurrentMapContext mapContext,
        IGeoAuthorizationService authService, ILogger<BlazorProjectSessionService> logger)
    {
        _client      = client;
        _pool        = pool;
        _registry    = registry;
        _services    = services;
        _mapInterop  = mapInterop;
        _mapContext  = mapContext;
        _authService = authService;
        _logger      = logger;
    }

    public Project? Current { get; private set; }
    public Project? RawCurrent => _liveRaw;
    public bool IsDirty { get; private set; }
    public IReadOnlyList<ProviderReconnectFailure> LastReconnectFailures { get; private set; } = [];
    public event EventHandler? DirtyChanged;
    public event EventHandler<Project>? Saved;
    public event EventHandler? CurrentChanged;
    public event EventHandler? LayerScopeChanged;
    public Func<Task<ProjectCloseChoice>>? CloseRequested { get; set; }

    // ── OpenAsync ─────────────────────────────────────────────────────────────

    /// <remarks>
    /// A later <see cref="OpenAsync"/>, <see cref="DiscardChangesAsync"/> or <see cref="CloseAsync"/> supersedes this
    /// one (XD01-515): it then returns at its next await without touching the pool, <see cref="Current"/>, the dirty
    /// flag or the map — so the session ends as the latest call left it, whatever order their reconnects finish in.
    /// </remarks>
    public async Task OpenAsync(Guid projectId, CancellationToken ct = default)
    {
        var generation = NextGeneration();
        DetachPoolTracking();

        var raw = await _client.GetByIdAsync(projectId, ct)
            ?? throw new KeyNotFoundException($"Project '{projectId}' not found.");
        if (IsSuperseded(generation)) return;

        var (resolved, parent) = await ResolveAsync(raw, ct);
        if (IsSuperseded(generation)) return;

        // _rawBaseline, _liveRaw, and Current must be three independent instances — for a
        // Kind == General Project, "resolved" is otherwise the very same object as "raw",
        // which would silently corrupt the baseline the moment a scope setter mutates Current.
        _rawBaseline = CloneRaw(raw);
        _liveRaw     = CloneRaw(raw);
        _parent      = parent;
        Current      = raw.Kind == ProjectKind.User ? resolved : CloneRaw(raw);
        LayerScopeChanged?.Invoke(this, EventArgs.Empty);

        _pool.ClearAll();
        if (!await ReconnectProvidersAsync(resolved.Providers, generation, ct)) return;
        await ApplyViewStateAsync(resolved.ViewState, ct);
        if (IsSuperseded(generation)) return;

        AttachPoolTracking();
        SetDirty(false);
        CurrentChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task<(Project Resolved, Project? Parent)> ResolveAsync(Project raw, CancellationToken ct)
    {
        if (raw.Kind != ProjectKind.User)
            return (raw, null);

        var parentId = raw.ParentProjectId
            ?? throw new InvalidOperationException($"User Project '{raw.Id}' has no ParentProjectId.");
        var parent = await _client.GetByIdAsync(parentId, ct)
            ?? throw new KeyNotFoundException($"Parent Project '{parentId}' not found.");

        return (ProjectResolver.Resolve(raw, parent), parent);
    }

    /// <summary>
    /// Restores <paramref name="providers"/> into the pool; <c>false</c> (nothing more restored, no failures reported)
    /// once <paramref name="generation"/> is superseded — checked after each reconnect, before its entry is restored.
    /// </summary>
    private async Task<bool> ReconnectProvidersAsync(List<ProjectProviderEntry>? providers, int generation, CancellationToken ct)
    {
        // Replaced wholesale (not appended) so a failure from a previous Open/Discard never
        // lingers once this pass has its own verdict for the same entries.
        var failures = new List<ProviderReconnectFailure>();

        if (providers is null)
        {
            LastReconnectFailures = failures;
            return true;
        }

        foreach (var entry in providers.OrderBy(p => p.Position))
        {
            try
            {
                var plugin = _registry.Find(entry.PluginId);
                if (plugin is null)
                {
                    const string reason = "Unknown provider plugin.";
                    _logger.LogWarning(
                        "Reconnect skipped — unknown plugin '{PluginId}' for provider '{Name}'",
                        entry.PluginId, entry.Name);
                    failures.Add(new ProviderReconnectFailure(entry.Name, entry.PluginId, reason));
                    continue;
                }

                var config = new ProviderConfig(entry.Values);
                var provider = await plugin.CreateAsync(config, _services, ct);
                if (IsSuperseded(generation)) return false;
                _pool.RestoreEntry(entry.Name, provider, entry.Position, entry.IsOpen, entry.IsEnabled, entry.IsActive,
                    entry.PluginId, entry.Values);
            }
            catch (Exception ex)
            {
                if (IsSuperseded(generation)) return false;
                _logger.LogWarning(ex,
                    "Reconnect failed for provider '{Name}' (plugin '{PluginId}') — skipped",
                    entry.Name, entry.PluginId);
                failures.Add(new ProviderReconnectFailure(entry.Name, entry.PluginId, ex.Message));
            }
        }

        LastReconnectFailures = failures;
        return true;
    }

    private Task ApplyViewStateAsync(ProjectViewState? view, CancellationToken ct) =>
        view is null ? Task.CompletedTask : _mapInterop.SetViewAsync(_mapContext.MapDivId, view.Lat, view.Lon, view.Zoom);

    // ── SaveAsync ─────────────────────────────────────────────────────────────

    public async Task SaveAsync(CancellationToken ct = default)
    {
        EnsureOpen();

        // Not the same object as Current below once a redirect happens mid-save — captured up
        // front so a fork created partway through still resolves against the right parent.
        var originalGeneral = Current!.Kind == ProjectKind.General ? Current : null;
        var targetId = Current.Id;
        var redirected = false;

        if (ScopeChanged(_liveRaw!.Providers, _rawBaseline!.Providers))
        {
            var result = await _client.UpdateProvidersAsync(targetId, _liveRaw.Providers, ct);
            (redirected, targetId) = Track(result, targetId, redirected);
        }
        if (ScopeChanged(_liveRaw.AssetTypeScope, _rawBaseline.AssetTypeScope))
        {
            var result = await _client.UpdateAssetTypeScopeAsync(targetId, _liveRaw.AssetTypeScope, ct);
            (redirected, targetId) = Track(result, targetId, redirected);
        }
        if (ScopeChanged(_liveRaw.LayerScope, _rawBaseline.LayerScope))
        {
            var result = await _client.UpdateLayerScopeAsync(targetId, _liveRaw.LayerScope, ct);
            (redirected, targetId) = Track(result, targetId, redirected);
        }
        if (ScopeChanged(_liveRaw.ViewState, _rawBaseline.ViewState))
        {
            var result = await _client.UpdateViewStateAsync(targetId, _liveRaw.ViewState, ct);
            (redirected, targetId) = Track(result, targetId, redirected);
        }

        var newRaw = await _client.GetByIdAsync(targetId, ct)
            ?? throw new KeyNotFoundException($"Project '{targetId}' not found after save.");

        if (redirected && originalGeneral is not null)
            _parent = originalGeneral;

        // See OpenAsync's comment: _rawBaseline/_liveRaw/Current must stay three independent
        // instances, or a later scope setter mutating Current would corrupt the new baseline.
        _rawBaseline = CloneRaw(newRaw);
        _liveRaw     = CloneRaw(newRaw);
        Current = newRaw.Kind == ProjectKind.User
            ? ProjectResolver.Resolve(newRaw, _parent ?? throw new InvalidOperationException(
                "Resolved User Project has no known parent."))
            : CloneRaw(newRaw);

        SetDirty(false);
        Saved?.Invoke(this, Current);
        if (redirected) CurrentChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── SaveAsAsync ("Save As") ───────────────────────────────────────────────

    public async Task SaveAsAsync(string name, string description, CancellationToken ct = default)
    {
        EnsureOpen();

        var parentId = Current!.Kind == ProjectKind.General
            ? Current.Id
            : Current.ParentProjectId ?? throw new InvalidOperationException(
                "Current Project has no General ancestor to fork from.");

        // Raw (possibly-null) working-copy scopes, not the resolved view — same reasoning as
        // SaveAsync: a scope the caller never touched should keep inheriting from the new
        // fork's parent, not get baked in as a permanent override.
        var newProject = new Project
        {
            Name            = name,
            Description     = description,
            ParentProjectId = parentId,
            Providers       = _liveRaw!.Providers,
            AssetTypeScope  = _liveRaw.AssetTypeScope,
            LayerScope      = _liveRaw.LayerScope,
            ViewState       = _liveRaw.ViewState,
        };

        var created = await _client.CreateAsync(newProject, ct);
        await OpenAsync(created.Id, ct);
    }

    private static (bool Redirected, Guid TargetId) Track(Project result, Guid previousTargetId, bool alreadyRedirected) =>
        result.Id != previousTargetId ? (true, result.Id) : (alreadyRedirected, previousTargetId);

    private static bool ScopeChanged<T>(T? live, T? baseline) =>
        !string.Equals(JsonSerializer.Serialize(live, DiffOptions), JsonSerializer.Serialize(baseline, DiffOptions), StringComparison.Ordinal);

    // ── DiscardChangesAsync ───────────────────────────────────────────────────

    public async Task DiscardChangesAsync(CancellationToken ct = default)
    {
        EnsureOpen();
        var generation = NextGeneration();
        DetachPoolTracking();

        _liveRaw = CloneRaw(_rawBaseline!);
        Current = _rawBaseline!.Kind == ProjectKind.User
            ? ProjectResolver.Resolve(_rawBaseline, _parent ?? throw new InvalidOperationException(
                "Resolved User Project has no known parent."))
            : CloneRaw(_rawBaseline);
        LayerScopeChanged?.Invoke(this, EventArgs.Empty);

        _pool.ClearAll();
        if (!await ReconnectProvidersAsync(Current.Providers, generation, ct)) return;
        await ApplyViewStateAsync(Current.ViewState, ct);
        if (IsSuperseded(generation)) return;

        AttachPoolTracking();
        SetDirty(false);
    }

    // ── CloseAsync ────────────────────────────────────────────────────────────

    public Task CloseAsync(CancellationToken ct = default)
    {
        NextGeneration();
        DetachPoolTracking();

        _rawBaseline = null;
        _liveRaw     = null;
        _parent      = null;
        Current      = null;
        LayerScopeChanged?.Invoke(this, EventArgs.Empty);

        _pool.ClearAll();
        SetDirty(false);
        CurrentChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    // ── RequestCloseAsync ─────────────────────────────────────────────────────

    public async Task<bool> RequestCloseAsync()
    {
        if (!IsDirty) return true;
        if (CloseRequested is null) return false;

        return await CloseRequested.Invoke() switch
        {
            ProjectCloseChoice.SaveAndClose    => await SaveThenTrueAsync(),
            ProjectCloseChoice.DiscardAndClose => await DiscardThenTrueAsync(),
            _                                  => false,
        };
    }

    private async Task<bool> SaveThenTrueAsync() { await SaveAsync(); return true; }
    private async Task<bool> DiscardThenTrueAsync() { await DiscardChangesAsync(); return true; }

    // ── Scope setters ─────────────────────────────────────────────────────────

    public void SetAssetTypeScope(ProjectAssetTypeScope scope)
    {
        EnsureOpen();
        _liveRaw!.AssetTypeScope = scope;
        Current!.AssetTypeScope  = scope;
        SetDirty(true);
    }

    public void SetLayerScope(ProjectLayerScope scope)
    {
        EnsureOpen();
        _liveRaw!.LayerScope = scope;
        Current!.LayerScope  = scope;
        SetDirty(true);
        LayerScopeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ResetLayerScope()
    {
        EnsureOpen();
        if (_liveRaw!.Kind != ProjectKind.User)
            throw new InvalidOperationException("Only a User Project's LayerScope can be reset to inherit its parent's.");

        _liveRaw.LayerScope = null;
        Current!.LayerScope = (_parent ?? throw new InvalidOperationException(
            "Resolved User Project has no known parent.")).LayerScope;
        SetDirty(true);
        LayerScopeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetViewState(ProjectViewState viewState)
    {
        EnsureOpen();
        _liveRaw!.ViewState = viewState;
        Current!.ViewState  = viewState;
        SetDirty(true);
    }

    // ── Capability hint (XD01-148) ────────────────────────────────────────────

    public Task<bool> CanAsync(string permissionCode, CancellationToken ct = default) =>
        Current is null || Current.Kind == ProjectKind.User
            ? Task.FromResult(true)
            : _authService.HasPermissionAsync(permissionCode, ct);

    // ── Helpers ───────────────────────────────────────────────────────────────

    private void EnsureOpen()
    {
        if (Current is null || _liveRaw is null || _rawBaseline is null)
            throw new InvalidOperationException("No Project is open.");
    }

    /// <summary>Subscribes once: a second attach without a detach in between (XD01-515) must not double the handler.</summary>
    private void AttachPoolTracking()
    {
        _pool.Changed -= OnPoolChanged;
        _pool.Changed += OnPoolChanged;
    }

    private void DetachPoolTracking() => _pool.Changed -= OnPoolChanged;

    private int NextGeneration() => Interlocked.Increment(ref _generation);

    private bool IsSuperseded(int generation) => Volatile.Read(ref _generation) != generation;

    private void OnPoolChanged(object? sender, EventArgs e)
    {
        // Re-materialize on every change (not just the first) so SaveAsync always diffs against
        // the pool's current state — there's no per-mutation setter for Providers the way the
        // other three scopes have (SetAssetTypeScope/SetLayerScope/SetViewState).
        var snapshot = _pool.ToPersistedEntries();
        _liveRaw!.Providers = snapshot;
        Current!.Providers  = snapshot;
        SetDirty(true);
    }

    private void SetDirty(bool value)
    {
        if (IsDirty == value) return;
        IsDirty = value;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    private static Project CloneRaw(Project source) => new()
    {
        Id              = source.Id,
        Name            = source.Name,
        Description     = source.Description,
        OrganizationId  = source.OrganizationId,
        CreatedByUserId = source.CreatedByUserId,
        CreatedAt       = source.CreatedAt,
        UpdatedAt       = source.UpdatedAt,
        SchemaVersion   = source.SchemaVersion,
        Kind            = source.Kind,
        ParentProjectId = source.ParentProjectId,
        Providers       = source.Providers is null ? null : [.. source.Providers],
        AssetTypeScope  = source.AssetTypeScope is null ? null : new ProjectAssetTypeScope
        {
            VisibleAssetTypeIds = [.. source.AssetTypeScope.VisibleAssetTypeIds]
        },
        LayerScope = CloneLayerScope(source.LayerScope),
        ViewState = source.ViewState is null ? null : new ProjectViewState
        {
            Lat  = source.ViewState.Lat,
            Lon  = source.ViewState.Lon,
            Zoom = source.ViewState.Zoom
        },
    };

    // A deep copy through JSON (XD01-501): schema v2's entries carry nested style overrides and
    // classification classes, which a shallow list copy would share between the baseline and the
    // live copy, hiding an in-place edit from SaveAsync's diff.
    private static ProjectLayerScope? CloneLayerScope(ProjectLayerScope? scope) =>
        scope is null ? null : JsonSerializer.Deserialize<ProjectLayerScope>(JsonSerializer.Serialize(scope, DiffOptions), DiffOptions);

    public void Dispose() => DetachPoolTracking();
}
