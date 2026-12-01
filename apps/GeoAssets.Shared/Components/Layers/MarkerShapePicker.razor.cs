using GeoAssets.Core.Models;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerLegend;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// Picks a point's <see cref="MarkerShape"/> (XD01-509): one radio button per shape (<see cref="MarkerShapes.All"/>, each a
/// small SVG of its outline — <see cref="MarkerShapeOutlines"/> — labelled <c>layerStyle.markerShape.{name}</c>, id
/// <c>{IdPrefix}-shape-{name}</c>) in a radio group <c>{IdPrefix}-shape</c>; the checked one is <see cref="Value"/>, else
/// <see cref="Inherited"/>. With <see cref="AllowInherit"/>, ↺ (<c>{IdPrefix}-shape-inherit</c>) sets it back to
/// <c>null</c> (inherit).
/// <para>With <see cref="ProjectShapes"/> (XD01-511 — the style drawer passes the Project's library; the catalog's forms
/// never do, as the catalog can't name a Project shape) a second radio group <c>{IdPrefix}-project-shapes</c>, "Project
/// shapes", lists them (id <c>{IdPrefix}-shape-custom-{id:N}</c>, labelled by name); picking one raises
/// <see cref="SymbolPicked"/>. ＋ (<c>{IdPrefix}-shape-new</c>) opens <see cref="MarkerShapeEditorDialog"/>: the new shape is
/// added to the library (<see cref="LayerScopeWorkspace.Apply"/>) and picked.</para>
/// </summary>
public partial class MarkerShapePicker
{
    [Inject] private IServiceProvider Services { get; set; } = null!;

    /// <summary>The shape set; <c>null</c> = none (inherited).</summary>
    [Parameter] public MarkerShape? Value { get; set; }

    /// <summary>Raised with the picked shape (<c>null</c> = inherit).</summary>
    [Parameter] public EventCallback<MarkerShape?> ValueChanged { get; set; }

    /// <summary>The shape drawn when <see cref="Value"/> is <c>null</c> (shown checked then).</summary>
    [Parameter] public MarkerShape Inherited { get; set; } = MarkerShape.Circle;

    /// <summary>Whether a set shape can be reset to inherit.</summary>
    [Parameter] public bool AllowInherit { get; set; }

    /// <summary>A unique prefix for the controls' ids.</summary>
    [Parameter, EditorRequired] public string IdPrefix { get; set; } = string.Empty;

    /// <summary>The Project's shapes offered (XD01-511); <c>null</c> = none (no "Project shapes" group).</summary>
    [Parameter] public IReadOnlyList<ProjectMarkerSymbol>? ProjectShapes { get; set; }

    /// <summary>With <see cref="Value"/> <see cref="MarkerShape.Custom"/>, the Project shape set (XD01-511).</summary>
    [Parameter] public Guid? SymbolId { get; set; }

    /// <summary>With <see cref="Inherited"/> <see cref="MarkerShape.Custom"/>, the Project shape inherited (XD01-511).</summary>
    [Parameter] public Guid? InheritedSymbolId { get; set; }

    /// <summary>Raised with the Project shape picked (XD01-511).</summary>
    [Parameter] public EventCallback<Guid> SymbolPicked { get; set; }

    private bool _editing;

    private MarkerShape Shown => Value ?? Inherited;

    private Guid? ShownSymbol => Shown == MarkerShape.Custom ? (Value is null ? InheritedSymbolId : SymbolId) : null;

    private LayerScopeWorkspace? Workspace => Services.GetService<LayerScopeWorkspace>();

    private bool CanEditShapes => Workspace is not null;

    private Task Pick(MarkerShape? shape) => ValueChanged.InvokeAsync(shape);

    private Task PickSymbol(Guid id) => SymbolPicked.InvokeAsync(id);

    private Task SaveNewShapeAsync(ProjectMarkerSymbol symbol)
    {
        _editing = false;
        if (Workspace is not { } workspace) return Task.CompletedTask;
        workspace.Apply(LayerScopeEdits.UpsertMarkerSymbol(workspace.Current, symbol));
        return SymbolPicked.InvokeAsync(symbol.Id);
    }
}
