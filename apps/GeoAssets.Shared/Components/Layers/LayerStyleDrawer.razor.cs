using GeoAssets.Core.Interfaces;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerStyle;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// The layer style drawer (XD01-506): a non-blocking right-side panel (Bootstrap offcanvas, no backdrop — the map stays
/// usable) opened from the legend for one <see cref="LayerLegendItemKey"/>. It edits an isolated working copy
/// (<see cref="LayerStyleDraft"/>) of the scope entries of that asset type as the key's tenant serves it — the asset type,
/// its layers and rules read from that tenant's pool entry (<see cref="LayerStyleSources"/>), not the active provider — in
/// three tabs: Symbology, Classification and Scale & labels. Its footer: Live preview (on by default: every edit is drawn
/// through <see cref="LayerScopeWorkspace.SetPreview"/>, nothing marked dirty), Cancel (or Escape, or closing the panel:
/// the working copy is dropped and the map draws the current scope again), Apply (<see cref="LayerScopeWorkspace.Apply"/>:
/// the open Project's scope — dirty, saved by Save/autosave — else the session-only one) and, for a user who may write the
/// catalog (<see cref="LayerCatalogPromotion.RequiredPermissions"/>) on a writable source, Promote to global catalog
/// (<see cref="LayerCatalogPromotion"/> through <see cref="ILayerCatalogWriter"/>, then the rest applied as Apply does) — a
/// Project shape (XD01-511) stays the Project's override, as its confirmation says (<c>layer-style-promote-project-shapes</c>).
/// </summary>
public partial class LayerStyleDrawer
{
    private static readonly LayerStyleDrawerTab[] Tabs =
        [LayerStyleDrawerTab.Symbology, LayerStyleDrawerTab.Classification, LayerStyleDrawerTab.ScaleAndLabels];

    [Inject] private IProviderPool Pool { get; set; } = null!;
    [Inject] private IProjectSessionService Session { get; set; } = null!;
    [Inject] private LayerScopeWorkspace Workspace { get; set; } = null!;
    [Inject] private ILayerCatalogWriter CatalogWriter { get; set; } = null!;
    [Inject] private IServiceProvider Services { get; set; } = null!;
    [Inject] private ILogger<LayerStyleDrawer> Logger { get; set; } = null!;

    /// <summary>The legend item whose style is edited.</summary>
    [Parameter, EditorRequired] public LayerLegendItemKey Key { get; set; } = null!;

    /// <summary>The tab shown when the drawer opens for <see cref="Key"/>.</summary>
    [Parameter] public LayerStyleDrawerTab InitialTab { get; set; }

    /// <summary>Raised when the drawer is done (cancelled, applied or promoted) — the host removes it.</summary>
    [Parameter] public EventCallback OnClosed { get; set; }

    private ElementReference _root;
    private LayerLegendItemKey? _loadedKey;
    private LayerStyleSource? _source;
    private LayerStyleDraft? _draft;
    private LayerClassificationWizard _wizard = new(null);
    private IReadOnlyList<string> _attributeKeys = [];
    private LayerStyleTileAttributes? _tileAttributes;
    private LayerStyleDrawerTab _tab;
    private bool _livePreview = true;
    private bool _edited;
    private bool _closing;
    private bool _busy;
    private bool _canPromote;
    private bool _confirmingPromote;
    private bool _focusPending;
    private string? _message;
    private readonly CancellationTokenSource _cts = new();

    private string Title => _source is { } source
        ? L.GetString("layerStyle.title", source.AssetType.Name)
        : L["layerStyle.titleNone"];

    private string SourceLabel => _source?.TenantDomain ?? L["map.legend.kernel"];

    private static string TabKey(LayerStyleDrawerTab tab) => tab switch
    {
        LayerStyleDrawerTab.Classification => "layerStyle.tab.classification",
        LayerStyleDrawerTab.ScaleAndLabels => "layerStyle.tab.scale",
        _ => "layerStyle.tab.symbology",
    };

    private static string TabId(LayerStyleDrawerTab tab) => $"layer-style-tab-{tab}";

    protected override void OnInitialized()
    {
        Session.LayerScopeChanged += OnScopeChanged;
        Workspace.EphemeralChanged += OnScopeChanged;
    }

    protected override async Task OnParametersSetAsync()
    {
        if (Equals(_loadedKey, Key)) return;
        Load();
        _canPromote = _source is { CanPromote: true } && await MayWriteCatalogAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender && !_focusPending) return;
        _focusPending = false;
        try
        {
            await _root.FocusAsync();
        }
        catch (InvalidOperationException)
        {
            // Not rendered in a browser (prerendering, tests): nothing to focus.
        }
    }

    private void Load()
    {
        _loadedKey = Key;
        Workspace.ClearPreview();
        _source = LayerStyleSources.Find(Pool.All, Key);
        _draft = _source is null ? null : LayerStyleDraft.From(Workspace.Current, Key.TenantDomain, Key.AssetTypeId, _source.Rules);
        _wizard = new LayerClassificationWizard(_draft?.Classification);
        _attributeKeys = _source is null ? [] : AssetTypeAttributeKeys.Of(_source.AssetType, _source.Rules);
        RefreshTileAttributes();
        _tab = Key.ClassIndex is not null ? LayerStyleDrawerTab.Classification : InitialTab;
        _edited = false;
        _confirmingPromote = false;
        _message = null;
        _focusPending = true;
    }

    private async Task<bool> MayWriteCatalogAsync()
    {
        if (Services.GetService<IGeoAuthorizationService>() is not { } authorization) return false;
        try
        {
            foreach (var permission in LayerCatalogPromotion.RequiredPermissions)
            {
                if (!await authorization.HasPermissionAsync(permission, _cts.Token)) return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Could not evaluate the catalog permissions; Promote stays hidden");
            return false;
        }
    }

    // ── Editing and preview ──────────────────────────────────────────────

    private void SelectTab(LayerStyleDrawerTab tab) => _tab = tab;

    private void OnTabKeyDown(KeyboardEventArgs e, LayerStyleDrawerTab tab)
    {
        var index = Array.IndexOf(Tabs, tab);
        var next = e.Key switch
        {
            "ArrowRight" => (index + 1) % Tabs.Length,
            "ArrowLeft" => (index + Tabs.Length - 1) % Tabs.Length,
            "Home" => 0,
            "End" => Tabs.Length - 1,
            _ => -1,
        };
        if (next >= 0) _tab = Tabs[next];
    }

    private void OnDraftChanged()
    {
        _edited = true;
        _message = null;
        RefreshTileAttributes();
        Preview();
    }

    // XD01-512: on a MapLibre map, what the attribute pickers say of each attribute — under the scope the draft would make.
    private void RefreshTileAttributes()
    {
        var mapLibre = Services.GetService<IOptions<MapInteropOptions>>()?.Value.RenderMode == MapRenderMode.MapLibre;
        _tileAttributes = mapLibre && _source is not null && _draft is not null
            ? LayerStyleTileAttributes.For(Pool.All, _source, _draft.MergeInto(Workspace.Current))
            : null;
    }

    private void Preview()
    {
        if (_draft is null || !_livePreview || !_edited || _closing) return;
        Workspace.SetPreview(_draft.MergeInto(Workspace.Current));
    }

    private void OnLivePreviewChanged(ChangeEventArgs e)
    {
        _livePreview = LayerStyleInputs.Checked(e.Value);
        if (_livePreview) Preview();
        else Workspace.ClearPreview();
    }

    // The legend changed the scope meanwhile (Apply drops the preview): preview the draft over the new scope — with its
    // marker shape library (XD01-511: a shape made from the picker is applied at once).
    private void OnScopeChanged(object? sender, EventArgs e) => _ = InvokeAsync(() =>
    {
        if (_draft is not null) _draft.MarkerSymbols = Workspace.Current?.MarkerSymbols ?? [];
        RefreshTileAttributes();
        Preview();
        StateHasChanged();
    });

    private Task OnKeyDown(KeyboardEventArgs e) =>
        string.Equals(e.Key, "Escape", StringComparison.Ordinal) && !_busy ? CancelAsync() : Task.CompletedTask;

    // ── Footer actions ───────────────────────────────────────────────────

    private Task CancelAsync()
    {
        _closing = true;
        Workspace.ClearPreview();
        return OnClosed.InvokeAsync();
    }

    private Task ApplyAsync()
    {
        if (_draft is null) return CancelAsync();
        _closing = true;
        Workspace.Apply(_draft.MergeInto(Workspace.Current));
        return OnClosed.InvokeAsync();
    }

    private async Task PromoteAsync()
    {
        if (_source is null || _draft is null || !_canPromote) return;
        _busy = true;
        _message = null;
        try
        {
            var plan = LayerCatalogPromotion.Plan(_source, _draft);
            await CatalogWriter.WriteAsync(_source, plan, _cts.Token);
            var scope = LayerCatalogPromotion.RemapScope(Workspace.Current, _draft.TenantDomain, _draft.AssetTypeId, plan.RuleIdMap);
            _draft.AfterPromotion(plan);
            _closing = true;
            Workspace.Apply(_draft.MergeInto(scope));
            await OnClosed.InvokeAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException
            || (ex is OperationCanceledException && !_cts.IsCancellationRequested))
        {
            Logger.LogWarning(ex, "Promoting the style of asset type {AssetTypeId} to the catalog failed", _source.AssetType.Id);
            _message = L.GetString("layerStyle.promoteFailed", ex.Message);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // The drawer went away mid-promotion; the writes made so far stay in the catalog.
        }
        finally
        {
            _busy = false;
            _confirmingPromote = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Session.LayerScopeChanged -= OnScopeChanged;
            Workspace.EphemeralChanged -= OnScopeChanged;
            _cts.Cancel();
            _cts.Dispose();

            // Closed without Apply (the panel went away): the map draws the current scope again.
            Workspace.ClearPreview();
        }

        base.Dispose(disposing);
    }
}
