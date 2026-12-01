using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// The Project shape editor (XD01-511): a modal dialog (<c>role="dialog"</c>, <c>aria-modal="true"</c>, labelled by
/// <c>{IdPrefix}-title</c>; Escape cancels) creating a shape of the Project's library or editing one (<see cref="Symbol"/>):
/// its name (<c>{IdPrefix}-name</c>), its SVG path data (<c>{IdPrefix}-path</c>, parsed as typed by
/// <see cref="SvgPathOutline.Parse"/>), a pasted SVG document (<c>{IdPrefix}-svg</c> — only its paths' <c>d</c> are read,
/// <see cref="SvgPathOutline.ParseSvg"/>; nothing of it is rendered), a template (<c>{IdPrefix}-template</c>,
/// <see cref="MarkerShapeTemplates"/>), its anchor (<c>{IdPrefix}-anchor</c>), a live preview at 8, 16 and 32 px on a light
/// and a dark background, and the parser's message (<c>{IdPrefix}-status</c>, <c>role="status"</c>). Save
/// (<c>{IdPrefix}-save</c>) raises <see cref="OnSave"/> with the shape — a new id for a new one, the same id (and a new
/// version when the outline changed) for an edited one; it is disabled while the outline is refused, the name is blank, or a
/// new shape would exceed <see cref="ProjectMarkerSymbol.MaxPerProject"/>. The host applies it to the scope.
/// </summary>
public partial class MarkerShapeEditorDialog
{
    private static readonly int[] PreviewSizes = [8, 16, 32];
    private static readonly string[] Themes = ["light", "dark"];

    /// <summary>The shape edited; <c>null</c> = a new one.</summary>
    [Parameter] public ProjectMarkerSymbol? Symbol { get; set; }

    /// <summary>How many shapes the library holds now (a new one is refused at <see cref="ProjectMarkerSymbol.MaxPerProject"/>).</summary>
    [Parameter] public int LibraryCount { get; set; }

    /// <summary>A unique prefix for the controls' ids.</summary>
    [Parameter] public string IdPrefix { get; set; } = "marker-shape-editor";

    /// <summary>Raised with the saved shape.</summary>
    [Parameter] public EventCallback<ProjectMarkerSymbol> OnSave { get; set; }

    /// <summary>Raised when the dialog is cancelled.</summary>
    [Parameter] public EventCallback OnCancel { get; set; }

    private ProjectMarkerSymbol? _loaded;
    private bool _initialized;
    private string _name = string.Empty;
    private string _path = string.Empty;
    private string _svg = string.Empty;
    private string _template = string.Empty;
    private MarkerSymbolAnchor _anchor = MarkerSymbolAnchor.Center;
    private MarkerOutlineResult _result = SvgPathOutline.Parse(null);
    private MarkerOutlineResult? _svgResult;

    private bool IsNew => Symbol is null;

    private bool AtLimit => IsNew && LibraryCount >= ProjectMarkerSymbol.MaxPerProject;

    private bool NameMissing => string.IsNullOrWhiteSpace(_name);

    private bool CanSave => _result.IsValid && !NameMissing && !AtLimit;

    private string Id(string name) => $"{IdPrefix}-{name}";

    protected override void OnParametersSet()
    {
        if (_initialized && ReferenceEquals(_loaded, Symbol)) return;
        _initialized = true;
        _loaded = Symbol;
        _name = Symbol?.Name ?? string.Empty;
        _path = Symbol?.Outline ?? string.Empty;
        _anchor = Symbol?.Anchor ?? MarkerSymbolAnchor.Center;
        _svg = string.Empty;
        _svgResult = null;
        _template = string.Empty;
        _result = SvgPathOutline.Parse(_path);
    }

    private void OnNameChanged(ChangeEventArgs e) => _name = e.Value?.ToString() ?? string.Empty;

    private void OnPathInput(ChangeEventArgs e)
    {
        _path = e.Value?.ToString() ?? string.Empty;
        _result = SvgPathOutline.Parse(_path);
    }

    private void OnSvgChanged(ChangeEventArgs e)
    {
        _svg = e.Value?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(_svg))
        {
            _svgResult = null;
            return;
        }

        _svgResult = SvgPathOutline.ParseSvg(_svg);
        if (_svgResult.IsValid && SvgPathOutline.ExtractPathData(_svg) is { Length: > 0 } d)
        {
            _path = d;
            _result = _svgResult;
        }
    }

    private void OnTemplateChanged(ChangeEventArgs e)
    {
        _template = e.Value?.ToString() ?? string.Empty;
        var template = MarkerShapeTemplates.All.FirstOrDefault(t => string.Equals(t.Key, _template, StringComparison.Ordinal));
        if (template.Key is null) return;
        _path = template.PathData;
        _result = SvgPathOutline.Parse(_path);
        _anchor = template.Anchor ?? MarkerSymbolAnchor.Center;
        if (NameMissing) _name = L["layerStyle.shapes.template." + template.Key];
    }

    private void OnAnchorChanged(ChangeEventArgs e) =>
        _anchor = string.Equals(e.Value?.ToString(), "bottom", StringComparison.Ordinal) ? MarkerSymbolAnchor.Bottom : MarkerSymbolAnchor.Center;

    private string StatusText(MarkerOutlineResult result) => result.Error switch
    {
        null => L.GetString("layerStyle.shapes.editor.valid", result.Rings, result.Points),
        MarkerOutlineError.Syntax => L.GetString("layerStyle.shapes.error.syntax", result.Position + 1),
        MarkerOutlineError.TooLong => L.GetString("layerStyle.shapes.error.tooLong", MarkerOutlineLimits.MaxTextLength, MarkerOutlineLimits.MaxSvgTextLength),
        MarkerOutlineError.TooManyPoints => L.GetString("layerStyle.shapes.error.tooManyPoints", MarkerOutlineLimits.MaxPoints),
        MarkerOutlineError.TooManyRings => L.GetString("layerStyle.shapes.error.tooManyRings", MarkerOutlineLimits.MaxRings),
        { } error => L["layerStyle.shapes.error." + KeyOf(error)],
    };

    private static string KeyOf(MarkerOutlineError error) => error switch
    {
        MarkerOutlineError.Empty => "empty",
        MarkerOutlineError.Degenerate => "degenerate",
        MarkerOutlineError.NotSvg => "notSvg",
        MarkerOutlineError.NoPath => "noPath",
        _ => "syntax",
    };

    private string? PreviewPath(int size) =>
        _result.Outline is { } outline ? SvgPathOutline.Scaled(outline, size / 2.0, size / 2.0, (size / 2.0) - 0.5) : null;

    private Task SaveAsync()
    {
        if (!CanSave) return Task.CompletedTask;
        var anchor = _anchor == MarkerSymbolAnchor.Bottom ? MarkerSymbolAnchor.Bottom : (MarkerSymbolAnchor?)null;
        return OnSave.InvokeAsync(ProjectMarkerSymbols.Create(Symbol?.Id ?? Guid.NewGuid(), _name, _result, anchor));
    }

    private Task CancelAsync() => OnCancel.InvokeAsync();

    private Task OnKeyDown(KeyboardEventArgs e) =>
        string.Equals(e.Key, "Escape", StringComparison.Ordinal) ? CancelAsync() : Task.CompletedTask;
}
