using GeoAssets.Core.Classification;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// The state of the style drawer's automatic classification wizard (XD01-506): the field, method, class count, palette and
/// size ramp chosen, and <see cref="ComputeAsync"/> — the server's classes (XD01-502) for that tenant, written as a static
/// <see cref="ProjectClassificationScheme"/> into the <see cref="LayerStyleDraft"/>. A view model: no UI, no JS.
/// </summary>
public sealed class LayerClassificationWizard
{
    /// <summary>The smallest size of a graduated ramp the wizard offers by default.</summary>
    public const double DefaultMinSize = 4;

    /// <summary>The largest size of a graduated ramp the wizard offers by default.</summary>
    public const double DefaultMaxSize = 16;

    /// <summary>Starts the wizard from <paramref name="existing"/> (the draft's scheme), else from defaults.</summary>
    public LayerClassificationWizard(ProjectClassificationScheme? existing)
    {
        if (existing is null) return;
        Field = existing.FieldName;
        Method = existing.Method;
        ClassCount = Math.Clamp(existing.Classes.Count, LayerClassificationSchemes.MinClassCount, LayerClassificationSchemes.MaxClassCount);
        PaletteId = string.IsNullOrWhiteSpace(existing.PaletteId) ? LayerStylePalettes.DefaultFor(existing.Method == ProjectClassificationMethod.UniqueValues) : existing.PaletteId;
        Graduated = existing.MinSize is not null && existing.MaxSize is not null;
        MinSize = existing.MinSize ?? DefaultMinSize;
        MaxSize = existing.MaxSize ?? DefaultMaxSize;
    }

    /// <summary>The attribute classified.</summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>How its values are split.</summary>
    public ProjectClassificationMethod Method { get; set; } = ProjectClassificationMethod.UniqueValues;

    /// <summary>How many classes (ranges) or at most how many categories (unique values).</summary>
    public int ClassCount { get; set; } = 5;

    /// <summary>The palette the class colors are drawn from.</summary>
    public string PaletteId { get; set; } = LayerStylePalettes.Set2Id;

    /// <summary>Whether the symbol sizes are graduated over the classes.</summary>
    public bool Graduated { get; set; }

    /// <summary>The smallest graduated size in pixels.</summary>
    public double MinSize { get; set; } = DefaultMinSize;

    /// <summary>The largest graduated size in pixels.</summary>
    public double MaxSize { get; set; } = DefaultMaxSize;

    /// <summary>Whether a computation is running.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>Why the last computation gave no classes; <c>null</c> after a success or before any.</summary>
    public AttributeClassificationFailure? Failure { get; private set; }

    /// <summary>The server's detail of <see cref="Failure"/>, when it sent one.</summary>
    public string? FailureDetail { get; private set; }

    /// <summary>Whether the last computation found more distinct values than it answered.</summary>
    public bool Truncated { get; private set; }

    /// <summary>How many features had the attribute at the last computation.</summary>
    public long? TotalCount { get; private set; }

    /// <summary>Whether <see cref="Field"/> can be classified (non-blank, accepted by the endpoint's field rules).</summary>
    public bool CanCompute =>
        !IsBusy && !string.IsNullOrWhiteSpace(Field)
        && LayerClassificationSchemes.Request(Field, Method, ClassCount).FindDefect(Guid.Empty.ToString()) is null;

    /// <summary>
    /// Asks <paramref name="client"/> for the classes of <see cref="Field"/> on <paramref name="source"/>'s server and, on
    /// success, sets <paramref name="draft"/>'s <see cref="LayerStyleDraft.Classification"/> to the new scheme. A source
    /// that is not a server fails with <see cref="AttributeClassificationFailure.Unavailable"/>. Returns whether classes
    /// were computed.
    /// </summary>
    public async Task<bool> ComputeAsync(
        IAttributeClassificationClient client, LayerStyleSource source, LayerStyleDraft draft, IFormatProvider? format, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(draft);
        Failure = null;
        FailureDetail = null;
        Truncated = false;
        TotalCount = null;
        if (source.BaseAddress is not { } baseAddress)
        {
            Failure = AttributeClassificationFailure.Unavailable;
            return false;
        }

        IsBusy = true;
        try
        {
            var request = LayerClassificationSchemes.Request(Field, Method, ClassCount);
            var outcome = await client.ClassifyAsync(baseAddress, source.TenantDomain, source.AssetType.Id, request, ct).ConfigureAwait(false);
            return Accept(outcome, draft, format);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Writes <paramref name="outcome"/> into the wizard and, when it holds classes, into <paramref name="draft"/>.</summary>
    public bool Accept(AttributeClassificationOutcome outcome, LayerStyleDraft draft, IFormatProvider? format)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(draft);
        if (outcome.Classification is not { } classification)
        {
            Failure = outcome.Failure ?? AttributeClassificationFailure.Failed;
            FailureDetail = outcome.Detail;
            return false;
        }

        Failure = null;
        FailureDetail = null;
        Truncated = classification.Truncated;
        TotalCount = classification.TotalCount;
        draft.Classification = LayerClassificationSchemes.Build(
            classification, draft.TenantDomain, draft.AssetTypeId, Method, PaletteId,
            Graduated ? Math.Min(MinSize, MaxSize) : null,
            Graduated ? Math.Max(MinSize, MaxSize) : null,
            format);
        return true;
    }

    /// <summary>Chooses <paramref name="paletteId"/> and re-colors the draft's classes from it.</summary>
    public void SetPalette(string paletteId, LayerStyleDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        PaletteId = paletteId;
        if (draft.Classification is { } scheme) LayerClassificationSchemes.Recolor(scheme, paletteId);
    }

    /// <summary>Applies the size ramp (<see cref="Graduated"/>, <see cref="MinSize"/>, <see cref="MaxSize"/>) to the draft's scheme.</summary>
    public void ApplySizes(LayerStyleDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Classification is not { } scheme) return;
        scheme.MinSize = Graduated ? Math.Min(MinSize, MaxSize) : null;
        scheme.MaxSize = Graduated ? Math.Max(MinSize, MaxSize) : null;
    }

    /// <summary>A class color was edited by hand: the scheme's palette becomes <see cref="LayerStylePalettes.CustomId"/>.</summary>
    public void MarkCustomColors(LayerStyleDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        PaletteId = LayerStylePalettes.CustomId;
        if (draft.Classification is { } scheme) scheme.PaletteId = LayerStylePalettes.CustomId;
    }
}
