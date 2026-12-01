using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerLegend;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// The "Shapes" tab of the Layers panel (XD01-511): the open Project's marker shape library
/// (<see cref="ProjectLayerScope.MarkerSymbols"/>, through <see cref="LayerScopeWorkspace"/> — with no Project open, the
/// session-only scope) — each shape's preview, name and how many styles draw it, with Edit (<c>marker-shape-edit-{id:N}</c>:
/// rename, or a new outline — a new version, so the map draws the new image without a reload) and Delete
/// (<c>marker-shape-delete-{id:N}</c>; a shape in use asks first, then its uses draw circles,
/// <see cref="LayerScopeEdits.RemoveMarkerSymbol"/>), and New (<c>marker-shape-library-new</c>, disabled at
/// <see cref="ProjectMarkerSymbol.MaxPerProject"/>). Edits go through <see cref="LayerScopeWorkspace.Apply"/> — dirty, saved
/// by Save/autosave.
/// </summary>
public partial class MarkerShapeLibraryPanel
{
    [Inject] private LayerScopeWorkspace Workspace { get; set; } = null!;
    [Inject] private IProjectSessionService Session { get; set; } = null!;

    private bool _editing;
    private ProjectMarkerSymbol? _edited;
    private ProjectMarkerSymbol? _deleting;

    private List<ProjectMarkerSymbol> Symbols => Workspace.Current?.MarkerSymbols ?? [];

    private bool AtLimit => Symbols.Count >= ProjectMarkerSymbol.MaxPerProject;

    protected override void OnInitialized()
    {
        Session.LayerScopeChanged += OnScopeChanged;
        Workspace.EphemeralChanged += OnScopeChanged;
    }

    private void OnScopeChanged(object? sender, EventArgs e) => _ = InvokeAsync(StateHasChanged);

    private int UsesOf(ProjectMarkerSymbol symbol) => ProjectMarkerSymbols.UsesOf(Workspace.Current, symbol.Id);

    private void New()
    {
        _edited = null;
        _editing = true;
    }

    private void Edit(ProjectMarkerSymbol symbol)
    {
        _edited = symbol;
        _editing = true;
    }

    private void CloseEditor()
    {
        _editing = false;
        _edited = null;
    }

    private void Save(ProjectMarkerSymbol symbol)
    {
        CloseEditor();
        Workspace.Apply(LayerScopeEdits.UpsertMarkerSymbol(Workspace.Current, symbol));
    }

    private void Delete(ProjectMarkerSymbol symbol)
    {
        if (UsesOf(symbol) > 0)
        {
            _deleting = symbol;
            return;
        }

        Workspace.Apply(LayerScopeEdits.RemoveMarkerSymbol(Workspace.Current, symbol.Id));
    }

    private void ConfirmDelete()
    {
        if (_deleting is { } symbol) Workspace.Apply(LayerScopeEdits.RemoveMarkerSymbol(Workspace.Current, symbol.Id));
        _deleting = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Session.LayerScopeChanged -= OnScopeChanged;
            Workspace.EphemeralChanged -= OnScopeChanged;
        }

        base.Dispose(disposing);
    }
}
