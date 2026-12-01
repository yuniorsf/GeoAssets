using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>
/// Where the layer legend's <see cref="ProjectLayerScope"/> lives (XD01-504). With a Project open it is the session's:
/// <see cref="Current"/> is <see cref="IProjectSessionService.Current"/>'s, <see cref="Apply"/> calls
/// <see cref="IProjectSessionService.SetLayerScope"/> (dirty → Save/autosave; the map follows the session's
/// <c>LayerScopeChanged</c>, XD01-503). With none open the scope is ephemeral, kept here: <see cref="Apply"/> stores it in
/// <see cref="Ephemeral"/> and raises <see cref="EphemeralChanged"/> — the map applies <see cref="Current"/> on that event
/// (<c>IMapInterop.ApplyProjectLayerScopeAsync(divId, workspace.Current)</c>). The ephemeral scope is dropped when a Project
/// opens. Registered scoped by <see cref="PanelStateServiceExtensions.AddGeoAssetsPanelState"/>.
/// <para>A <see cref="Preview"/> (XD01-506, the style drawer's live preview) is drawn instead of <see cref="Current"/>
/// without being applied: the map draws <see cref="Effective"/> and follows <see cref="PreviewChanged"/>; nothing is marked
/// dirty. <see cref="Apply"/> drops the preview (the applied scope is what is drawn), as does opening or closing a Project.</para>
/// </summary>
public sealed class LayerScopeWorkspace : IDisposable
{
    private readonly IProjectSessionService _session;

    /// <summary>Creates the workspace over <paramref name="session"/>.</summary>
    public LayerScopeWorkspace(IProjectSessionService session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _session.CurrentChanged += OnCurrentChanged;
    }

    /// <summary>Whether a Project is open (the scope is the session's).</summary>
    public bool IsProjectOpen => _session.Current is not null;

    /// <summary>The scope the legend shows and the map draws: the open Project's, else <see cref="Ephemeral"/>.</summary>
    public ProjectLayerScope? Current => _session.Current is { } project ? project.LayerScope : Ephemeral;

    /// <summary>The scope edited with no Project open; <c>null</c> = none.</summary>
    public ProjectLayerScope? Ephemeral { get; private set; }

    /// <summary>A scope previewed on the map without being applied (XD01-506); <c>null</c> = none.</summary>
    public ProjectLayerScope? Preview { get; private set; }

    /// <summary>The scope the map draws: <see cref="Preview"/> while there is one, else <see cref="Current"/>.</summary>
    public ProjectLayerScope? Effective => Preview ?? Current;

    /// <summary>
    /// Whether "Reset to base project styles" applies: the open Project is a <see cref="ProjectKind.User"/> fork whose raw
    /// LayerScope overrides its parent's (<see cref="IProjectSessionService.RawCurrent"/>'s is not <c>null</c>).
    /// </summary>
    public bool CanResetToBase =>
        _session.Current is { Kind: ProjectKind.User } && _session.RawCurrent is { LayerScope: not null };

    /// <summary>Raised when <see cref="Ephemeral"/> changes (set by <see cref="Apply"/> without a Project, or dropped).</summary>
    public event EventHandler? EphemeralChanged;

    /// <summary>Raised when <see cref="Preview"/> is set or cleared by <see cref="SetPreview"/>/<see cref="ClearPreview"/>.</summary>
    public event EventHandler? PreviewChanged;

    /// <summary>Draws <paramref name="scope"/> on the map instead of <see cref="Current"/>, without applying it (XD01-506).</summary>
    public void SetPreview(ProjectLayerScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        Preview = scope;
        PreviewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Drops the preview: the map draws <see cref="Current"/> again. Does nothing without one.</summary>
    public void ClearPreview()
    {
        if (Preview is null) return;
        Preview = null;
        PreviewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Makes <paramref name="scope"/> the current scope: the open Project's (marking it dirty), else the ephemeral one. Drops
    /// any <see cref="Preview"/> first.
    /// </summary>
    public void Apply(ProjectLayerScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        // Dropped without its own event: the change applied right below makes the map draw Effective — now the applied scope.
        Preview = null;
        if (_session.Current is not null)
        {
            _session.SetLayerScope(scope);
            return;
        }

        Ephemeral = scope;
        EphemeralChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// "Reset to base project styles": the User fork inherits its General parent's scope again
    /// (<see cref="IProjectSessionService.ResetLayerScope"/>). Does nothing unless <see cref="CanResetToBase"/>.
    /// </summary>
    public void ResetToBase()
    {
        if (CanResetToBase) _session.ResetLayerScope();
    }

    /// <summary>Drops the ephemeral scope with no Project open (the map shows every layer's own style again).</summary>
    public void ClearEphemeral()
    {
        if (Ephemeral is null) return;
        Ephemeral = null;
        EphemeralChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnCurrentChanged(object? sender, EventArgs e)
    {
        ClearPreview();
        if (_session.Current is not null) ClearEphemeral();
    }

    /// <inheritdoc />
    public void Dispose() => _session.CurrentChanged -= OnCurrentChanged;
}
