using System.Globalization;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerStyle;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// The style drawer's automatic classification wizard (XD01-506): an attribute (the asset type's known ones suggested, free
/// text accepted), a method (unique values, equal interval, quantiles), 2–12 classes, a palette
/// (<see cref="LayerStylePalettes"/>), an optional size ramp, and "Compute classes" — the server's classes for the legend
/// item's tenant (<see cref="IAttributeClassificationClient"/>, XD01-502) kept as the draft's static
/// <see cref="ProjectClassificationScheme"/>, whose classes are then edited in a table (label, color, visible, selectable).
/// A refusal (not numeric, timeout, unavailable…) is shown inline.
/// </summary>
public partial class LayerStyleClassificationTab
{
    private static readonly ProjectClassificationMethod[] Methods =
        [ProjectClassificationMethod.UniqueValues, ProjectClassificationMethod.EqualInterval, ProjectClassificationMethod.Quantiles];

    [Inject] private IAttributeClassificationClient Client { get; set; } = null!;

    /// <summary>The asset type classified.</summary>
    [Parameter, EditorRequired] public LayerStyleSource Source { get; set; } = null!;

    /// <summary>The working copy the scheme is written into.</summary>
    [Parameter, EditorRequired] public LayerStyleDraft Draft { get; set; } = null!;

    /// <summary>The wizard's state (kept by the drawer across tab switches).</summary>
    [Parameter, EditorRequired] public LayerClassificationWizard Wizard { get; set; } = null!;

    /// <summary>The attribute names the field picker suggests.</summary>
    [Parameter] public IReadOnlyList<string> AttributeKeys { get; set; } = [];

    /// <summary>On a MapLibre map, whether each attribute is in the tiles (XD01-512); <c>null</c> = no marks.</summary>
    [Parameter] public LayerStyleTileAttributes? TileAttributes { get; set; }

    /// <summary>Raised after every edit of the draft.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    private CancellationTokenSource? _cts;

    private IReadOnlyList<string> RampPreview =>
        LayerStylePalettes.Colors(
            Wizard.PaletteId,
            Draft.Classification?.Classes.Count is > 0 and var n ? n : Wizard.ClassCount,
            Draft.Classification?.Classes.Select(c => c.Color).ToList());

    private static string MethodKey(ProjectClassificationMethod method) => method switch
    {
        ProjectClassificationMethod.EqualInterval => "layerStyle.classify.method.equalInterval",
        ProjectClassificationMethod.Quantiles => "layerStyle.classify.method.quantiles",
        _ => "layerStyle.classify.method.uniqueValues",
    };

    private static string FailureKey(AttributeClassificationFailure failure) => failure switch
    {
        AttributeClassificationFailure.NonNumeric => "layerStyle.classify.error.nonNumeric",
        AttributeClassificationFailure.Timeout => "layerStyle.classify.error.timeout",
        AttributeClassificationFailure.Unavailable => "layerStyle.classify.error.unavailable",
        AttributeClassificationFailure.InvalidRequest => "layerStyle.classify.error.invalid",
        AttributeClassificationFailure.Unreachable => "layerStyle.classify.error.unreachable",
        _ => "layerStyle.classify.error.failed",
    };

    private void OnMethodChanged(ChangeEventArgs e)
    {
        if (!Enum.TryParse<ProjectClassificationMethod>(e.Value?.ToString(), out var method)) return;
        var wasCategories = Wizard.Method == ProjectClassificationMethod.UniqueValues;
        Wizard.Method = method;
        var isCategories = method == ProjectClassificationMethod.UniqueValues;
        if (wasCategories != isCategories && Draft.Classification is null)
            Wizard.PaletteId = LayerStylePalettes.DefaultFor(isCategories);
    }

    private void OnClassCountChanged(ChangeEventArgs e)
    {
        if (LayerStyleInputs.WholeNumber(e.Value) is { } count)
            Wizard.ClassCount = Math.Clamp(count, LayerClassificationSchemes.MinClassCount, LayerClassificationSchemes.MaxClassCount);
    }

    private Task OnPaletteChanged(ChangeEventArgs e)
    {
        Wizard.SetPalette(e.Value?.ToString() ?? LayerStylePalettes.ViridisId, Draft);
        return Changed();
    }

    private Task OnGraduatedChanged(ChangeEventArgs e)
    {
        Wizard.Graduated = LayerStyleInputs.Checked(e.Value);
        Wizard.ApplySizes(Draft);
        return Changed();
    }

    private Task OnMinSizeChanged(ChangeEventArgs e)
    {
        if (LayerStyleInputs.Number(e.Value) is { } size) Wizard.MinSize = Math.Max(1, size);
        Wizard.ApplySizes(Draft);
        return Changed();
    }

    private Task OnMaxSizeChanged(ChangeEventArgs e)
    {
        if (LayerStyleInputs.Number(e.Value) is { } size) Wizard.MaxSize = Math.Max(1, size);
        Wizard.ApplySizes(Draft);
        return Changed();
    }

    private async Task ComputeAsync()
    {
        if (_cts is not null) await _cts.CancelAsync();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        try
        {
            if (await Wizard.ComputeAsync(Client, Source, Draft, CultureInfo.CurrentCulture, token)) await Changed();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Superseded by a newer computation, or the drawer closed.
        }
    }

    private Task RemoveClassification()
    {
        Draft.Classification = null;
        return Changed();
    }

    private Task OnClassColorChanged(ProjectClassificationClass cls, ChangeEventArgs e)
    {
        cls.Color = e.Value?.ToString() ?? cls.Color;
        Wizard.MarkCustomColors(Draft);
        return Changed();
    }

    private Task Edit(Action edit)
    {
        edit();
        return Changed();
    }

    private Task Changed() => OnChanged.InvokeAsync();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }

        base.Dispose(disposing);
    }
}
