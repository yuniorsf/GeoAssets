using GeoAssets.Workflow.Registry;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Providers;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Components.Assets;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using GeoAssets.Workflow.Targets;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Components.Map;

public partial class MapWorkspace
{
    private const string _mapDivId = "geoassets-map";

    /// <summary>Whether this workspace's host route is not the active one (e.g. a persistent layout navigated elsewhere) — hides the container via CSS instead of unmounting it, so the map survives navigation.</summary>
    [Parameter] public bool Hidden { get; set; }

    private MapContainer?    _mapContainer;
    private MapToolBar?      _toolBar;
    private AssetForm?       _assetForm;
    private CandidatePicker? _candidatePicker;

    private bool _wasHidden;

    // The feature a selection frames once the render showing its properties panel is on the page (XD01-688).
    private string? _pendingFrameFeatureId;

    // ─── Confirmed writes the server refused (XD01-495) ────────────────────

    private IConfirmedFeatureWriter? _watchedWriter;
    private string? _writeRejection;

    /// <summary>Whether the active entry may create or update features — a silo only with its write access (XD01-495).</summary>
    private bool CanEditActive => FeatureEditing.CanEdit(Repository);

    /// <summary>Whether the active entry may delete features (XD01-495).</summary>
    private bool CanDeleteActive => FeatureEditing.CanDelete(Repository);

    // ─── Multi-selection tools (XD01-310) ──────────────────────────────────

    private MapSelectionCoordinator _selectionCoordinator = null!;

    // ─── Map tool bar (XD01-687) ───────────────────────────────────────────

    private const string EditPermission = "features:edit";

    [Inject] private IServiceProvider Services { get; set; } = null!;

    private bool _hasEditPermission = true;
    private string? _toolPreferencesKey;
    private int _toolScopeVersion;

    /// <summary>Why the tool bar's Draw is disabled on the active entry (XD01-687); null = Draw is allowed.</summary>
    private MapDrawDisabledReason? DrawDisabledReason => MapToolBarLogic.DrawDisabledReason(
        CanEditActive,
        Repository.GetRenderCapabilities().HasFlag(ProviderRenderCapabilities.InteractiveEditing),
        _hasEditPermission);

    // ─── Candidate picker state (XD01-152) ─────────────────────────────────

    private bool _pickerVisible;
    private string? _pickerTargetFeatureId;
    private IReadOnlyList<GeoFeature> _pickerCandidates = [];

    // ─── Context menu state ────────────────────────────────────────────────

    private bool   _contextVisible;
    private string _contextFeatureId = string.Empty;
    private string? _contextSource;
    private double _contextX;
    private double _contextY;

    private bool   _showDeleteConfirm;
    private string _pendingDeleteId   = string.Empty;
    private string _pendingDeleteName = string.Empty;

    // ─── Init ─────────────────────────────────────────────────────────────

    protected override void OnInitialized()
    {
        base.OnInitialized();
        Selection.Changed += OnSelectionChanged;

        _selectionCoordinator = new MapSelectionCoordinator(
            SelectionSet, SelectionResolver, SelectionInterop, SelectionLogger, _mapDivId, SelectionFence);
        _selectionCoordinator.StateChanged += OnSelectionToolsChanged;
        Pool.Changed += OnPoolChanged;
    }

    protected override async Task OnInitializedAsync()
    {
        await AssetSvc.InitializeAsync();
        await RefreshToolScopeAsync();
    }

    // Wakes Leaflet up after the container goes from CSS-hidden back to visible — Leaflet
    // doesn't notice a display:none -> display:block container resize on its own. Must run
    // after the DOM patch (OnAfterRenderAsync), not OnParametersSet, since invalidateSize()
    // needs the container's post-patch layout dimensions.
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        WatchActiveWriter();

        var justShown = _wasHidden && !Hidden;
        _wasHidden = Hidden;
        if (justShown) await MapInterop.InvalidateSizeAsync(_mapDivId);

        if (_pendingFrameFeatureId is { } featureId && _mapContainer is not null)
        {
            _pendingFrameFeatureId = null;
            await _mapContainer.PanToFeatureAsync(featureId);
        }
    }

    // ─── View ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Fits this workspace's map to <paramref name="extent"/> (XD01-311): a null or non-finite
    /// extent is a no-op returning false, and a single-point or zero-width/height extent is
    /// padded first so the map does not zoom all the way in (<see cref="MapExtentFitter"/>).
    /// Components that hold no reference to the workspace reach the same behaviour through
    /// <see cref="IMapOrderFocus"/>.
    /// </summary>
    public async Task<bool> FitToExtentAsync(OrderTargetExtent? extent)
    {
        if (MapExtentFitter.ToFitBounds(extent) is not { } bbox) return false;

        await MapInterop.FitBoundsAsync(_mapDivId, bbox);
        return true;
    }

    // ─── Selection ────────────────────────────────────────────────────────

    // Reflects any change to Selection, no matter which component made it (this page's own
    // draw/click handlers below, or AssetList's row click / delete flow) — a shared injected
    // service mutated elsewhere doesn't otherwise trigger this component's re-render. Also
    // preserves today's exact pan-on-select-but-not-on-draw behavior via IsNew: a freshly
    // drawn feature (IsNew true) is already visible where it was just drawn, so panning to it
    // would be pointless motion; a list/map-click selection (IsNew false) frames an
    // already-existing feature in the visible map area. The framing runs from OnAfterRenderAsync,
    // once the properties panel it measures is on the page (XD01-688).
    private void OnSelectionChanged() => _ = InvokeAsync(() =>
    {
        // Selecting a different feature (map click, AssetList row, etc.) while the candidate
        // picker is open is an implicit abandon — same silent no-op as declining/dismissing.
        if (_pickerVisible) ClosePicker();

        _pendingFrameFeatureId = Selection.Selected is { } feature && !Selection.IsNew ? feature.Id : null;
        StateHasChanged();
    });

    // ─── Draw events ──────────────────────────────────────────────────────

    // Feature drawing and the selection tools share Geoman's draw machinery, so only one is
    // armed at a time: starting a draw disarms the selection tool (geoassets.js's enableDraw has
    // already dropped it on the map; this brings the toolbar's pressed state in line).
    private async Task OnDrawModeChanged(GeometryType? mode)
    {
        if (!mode.HasValue) return;

        ClosePanel();
        if (_selectionCoordinator.Tool != MapSelectionTool.None)
            await _selectionCoordinator.SetToolAsync(MapSelectionTool.None);
    }

    private async Task OnFeatureDrawn(GeoFeature feature)
    {
        Selection.Select(feature, isNew: true);
        if (_toolBar is not null) await _toolBar.DrawingFinishedAsync();
    }

    private void OnFeatureEdited(GeoFeature feature) => StateHasChanged();

    // ─── Selection / click ────────────────────────────────────────────────

    private void OnFeatureSelected(GeoFeature feature) => Selection.Select(feature, isNew: false);

    private async Task OnFeatureClicked(string featureId)
    {
        // While the picker is open, clicking its target asset cycles candidates instead of
        // reopening the properties panel for it.
        if (_pickerVisible && string.Equals(featureId, _pickerTargetFeatureId, StringComparison.Ordinal))
        {
            _candidatePicker?.CycleNext();
            return;
        }

        // XD01-495: a silo's feature drawn only from its tiles or a bounded page is read whole from the silo first.
        var feature = await FeatureEditing.FindAsync(Repository, featureId);
        if (feature is not null)
            OnFeatureSelected(feature);
    }

    // ─── Multi-selection tools (XD01-310) ──────────────────────────────────

    private void OnSelectionToolsChanged() => _ = InvokeAsync(StateHasChanged);

    // …and arming a selection tool ends an active draw mode: the tool bar leaves Draw before it asks for the tool, and
    // geoassets.js's setSelectionTool cancels the Geoman draw itself.
    private Task OnSelectionToolRequested(MapSelectionTool tool) => _selectionCoordinator.SetToolAsync(tool);

    // ─── Map tool bar scope (XD01-687) ─────────────────────────────────────

    private void OnPoolChanged(object? sender, EventArgs e) => _ = InvokeAsync(async () =>
    {
        await RefreshToolScopeAsync();
        StateHasChanged();
    });

    /// <summary>
    /// Re-reads what the tool bar depends on for the active entry: where its remembered choices live (per signed-in user and
    /// tenant — <see cref="MapToolBarLogic.PreferencesKey"/>) and whether the caller holds <c>features:edit</c>. A silo's
    /// entry is decided by its write access alone (XD01-495): a scoped-role grant holds the permission on the silo's owner,
    /// not at home. Without an authorization service (MAUI) the permission is assumed, as the map always did.
    /// </summary>
    private async Task RefreshToolScopeAsync()
    {
        var version = ++_toolScopeVersion;
        var tenant = (Repository.UnwrapToConcrete() as IRemoteAssetProvider)?.TenantDomain;
        var user = await CurrentUserIdAsync();
        var hasEditPermission = tenant is not null || await HasEditPermissionAsync();
        if (version != _toolScopeVersion) return;

        _toolPreferencesKey = MapToolBarLogic.PreferencesKey(user, tenant);
        _hasEditPermission = hasEditPermission;
    }

    private async Task<string?> CurrentUserIdAsync()
    {
        if (Services.GetService<ICurrentUserAccessor>() is not { } accessor) return null;
        try
        {
            var user = await accessor.GetCurrentUserAsync();
            return string.IsNullOrWhiteSpace(user?.ExternalObjectId) ? null : user.ExternalObjectId;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SelectionLogger.LogDebug(ex, "Could not read the signed-in user; the map tool bar's choices are kept as anonymous");
            return null;
        }
    }

    private async Task<bool> HasEditPermissionAsync()
    {
        if (Services.GetService<IGeoAuthorizationService>() is not { } authorization) return true;
        try
        {
            return await authorization.HasPermissionAsync(EditPermission);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SelectionLogger.LogDebug(ex, "Could not evaluate {Permission}; the map tool bar's Draw stays enabled", EditPermission);
            return true;
        }
    }

    private Task OnSelectionGesture(MapSelectionGesture gesture) =>
        _selectionCoordinator.HandleGestureAsync(gesture);

    // The map only reports a selection click while it believes the click tool is armed; if the
    // coordinator disagrees (the tool was just switched off), the click is an ordinary one.
    private async Task OnSelectionClick((string FeatureId, bool Additive, string? TileSet) click)
    {
        if (!_selectionCoordinator.HandleClick(click.FeatureId, MapSelectionHitSource.Of(click.TileSet, Pool.Active)))
            await OnFeatureClicked(click.FeatureId);
    }

    // XD01-312: the order screen takes the selection from the scoped IMapSelectionSet (and its
    // fence from MapSelectionFenceMemory); the map only has to open it.
    private void OpenCreateOrderFromSelection() =>
        Navigation.NavigateTo(GeoAssets.Shared.Pages.ServiceOrders.CreateFromSelectionUri);

    // ─── Multi-candidate "Connect to…" picker (XD01-152) ───────────────────

    private void OnMultiCandidateFound((GeoFeature Feature, IReadOnlyList<GeoFeature> Candidates) found)
    {
        _pickerTargetFeatureId = found.Feature.Id;
        _pickerCandidates      = found.Candidates;
        _pickerVisible         = true;
        StateHasChanged();
    }

    private void OnCandidatesLinked(IReadOnlyList<GeoFeature> chosen)
    {
        if (_pickerTargetFeatureId is { } targetId && Repository.GetById(targetId) is { } feature)
        {
            foreach (var candidate in chosen)
                feature.Topology.Add(new TopoEdge { TargetId = candidate.Id, Kind = "connected-to", Weight = 1.0 });
            Repository.Update(feature);
        }
        ClosePicker();
    }

    private void CancelPicker() => ClosePicker();

    private void ClosePicker()
    {
        if (_candidatePicker?.CurrentHighlighted is { } highlighted)
            _ = MapInterop.ClearHighlightAsync(_mapDivId, highlighted.Id);

        _pickerVisible          = false;
        _pickerTargetFeatureId  = null;
        _pickerCandidates       = [];
        StateHasChanged();
    }

    // ─── Context menu ─────────────────────────────────────────────────────

    private void OnFeatureContextMenu((string FeatureId, double X, double Y, string? TileSet) ctx)
    {
        _contextFeatureId = ctx.FeatureId;
        _contextSource    = MapSelectionHitSource.Of(ctx.TileSet, Pool.Active);
        _contextX         = ctx.X;
        _contextY         = ctx.Y;
        _contextVisible   = true;
        StateHasChanged();
    }

    private void CloseContextMenu()
    {
        _contextVisible = false;
        StateHasChanged();
    }

    // XD01-370: a kernel feature action opens the generic create form with the clicked feature as the selection and the
    // action's order type chosen; the form creates the order through the generic service-order routes.
    private void ContextMenuFeatureAction(FeatureActionDescriptor action)
    {
        if (string.IsNullOrEmpty(_contextFeatureId)) return;

        SelectionSet.Replace([new MapSelectionEntry(_contextFeatureId, _contextSource)]);
        Navigation.NavigateTo(GeoAssets.Shared.Pages.ServiceOrders.CreateFromSelectionForOrderType(action.OrderTypeId));
    }

    private async Task ContextMenuEdit()
    {
        var feature = await FeatureEditing.FindAsync(Repository, _contextFeatureId);
        if (feature is not null)
            OnFeatureSelected(feature);
    }

    private async Task ContextMenuSave()
    {
        if (_assetForm is not null)
            await _assetForm.SaveAsync();
    }

    private async Task ContextMenuDelete()
    {
        if (!CanDeleteActive) return;
        var feature = await FeatureEditing.FindAsync(Repository, _contextFeatureId);
        if (feature is null) return;
        _pendingDeleteId   = feature.Id;
        _pendingDeleteName = string.IsNullOrEmpty(feature.Properties.Name)
            ? L["assets.noName"]
            : feature.Properties.Name;
        _showDeleteConfirm = true;
        StateHasChanged();
    }

    private void ConfirmContextDelete()
    {
        if (!string.IsNullOrEmpty(_pendingDeleteId) && CanDeleteActive)
        {
            Repository.Delete(_pendingDeleteId);
            if (string.Equals(Selection.Selected?.Id, _pendingDeleteId, StringComparison.Ordinal))
                ClosePanel();
        }
        _pendingDeleteId   = string.Empty;
        _pendingDeleteName = string.Empty;
        _showDeleteConfirm = false;
        StateHasChanged();
    }

    // ─── Form actions ─────────────────────────────────────────────────────

    private void OnFeatureSaved(GeoFeature _) => ClosePanel();
    private void ClosePanel() => Selection.Clear();

    /// <summary>
    /// Follows the active entry's confirmed writes (XD01-495): the entry can change at any time (the pool), so the
    /// subscription moves with it after each render. A refused write — already rolled back — is shown until dismissed.
    /// </summary>
    private void WatchActiveWriter()
    {
        var writer = Repository.UnwrapToConcrete() as IConfirmedFeatureWriter;
        if (ReferenceEquals(writer, _watchedWriter)) return;
        if (_watchedWriter is not null) _watchedWriter.WriteRejected -= OnWriteRejected;
        _watchedWriter = writer;
        if (writer is not null) writer.WriteRejected += OnWriteRejected;
    }

    private void OnWriteRejected(object? sender, FeatureWriteRejectedEventArgs e) => _ = InvokeAsync(() =>
    {
        _writeRejection = WriteRejectionNotice.TextOf(e.Result, L);
        StateHasChanged();
    });

    private void DismissWriteRejection() => _writeRejection = null;

    public async ValueTask DisposeAsync()
    {
        if (_watchedWriter is not null) _watchedWriter.WriteRejected -= OnWriteRejected;
        Selection.Changed -= OnSelectionChanged;
        Pool.Changed -= OnPoolChanged;
        _selectionCoordinator.StateChanged -= OnSelectionToolsChanged;
        _selectionCoordinator.Dispose();
        await AssetSvc.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
