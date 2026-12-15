using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.NeutralOperator.UI.Services.Occupancy;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.Workflow.Rules;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.NeutralOperator.UI.Components.ServiceOrders;

/// <summary>
/// Field editor for the occupancy of one order target's pole (XD01-315): shows the pole's six
/// regulated slots and its entries beyond them, lets the crew put together one change per slot
/// or entry — add, modify, remove, mark unidentified, add beyond the regulated slots — with a
/// live preview of the result, and stages or discards them on the order. Nothing here changes
/// the pole itself; that happens when the order is approved.
///
/// The working copy and every rule live in <see cref="OccupancyChangeDraft"/> and
/// <see cref="OccupancyEntryForm"/>; this class only wires them to the markup and to
/// <see cref="IOrderOccupancyStagingService"/>.
///
/// XD01-685: organizations and the pole show as people know them — the view's resolved names
/// (<see cref="TargetOccupancyView.OrganizationNames"/>, <see cref="TargetOccupancyView.PoleAlias"/>) with the ids as
/// copyable badges — and the occupant organization is picked by name from the view's organizations and, when the host
/// has one, its <see cref="IOrganizationRepository"/>; typing the id stays available, and is the only way when there is
/// nobody to pick from.
/// </summary>
public partial class OccupancyChangeEditor
{
    private readonly string _idPrefix = $"occ-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _lifetime = new();

    private string? _loadedKey;
    private TargetOccupancyView? _view;
    private OccupancyChangeDraft? _draft;
    private IReadOnlyList<OccupancyDraftRow> _rows = [];
    private OccupancyProjection? _preview;
    private string? _previewErrorKey;
    private string? _loadErrorKey;
    private string? _actionErrorKey;
    private bool _busy;

    private OccupancyEntryForm? _form;
    private string? _formRowKey;
    private int? _formSlotIndex;
    private bool _formAdds;
    private string _formLabel = string.Empty;
    private IReadOnlyDictionary<string, string> _formErrors = new Dictionary<string, string>(StringComparer.Ordinal);

    private bool _repositoryOrganizationsLoaded;
    private Dictionary<Guid, string> _repositoryOrganizations = [];
    private IReadOnlyList<OrganizationOption> _organizations = [];
    private bool _manualOrganizationRequested;

    [Inject] private IServiceProvider ServiceProvider { get; set; } = null!;
    [Inject] private ILogger<OccupancyChangeEditor> Logger { get; set; } = null!;

    [Parameter, EditorRequired] public string OrderId { get; set; } = string.Empty;
    [Parameter, EditorRequired] public string TargetId { get; set; } = string.Empty;
    [Parameter, EditorRequired] public WorkflowPrincipal Principal { get; set; } = null!;

    /// <summary>
    /// What to call the pole in the heading (its alias); the view's <see cref="TargetOccupancyView.PoleAlias"/>, else
    /// <c>common.unnamedAsset</c>, when omitted. The pole's feature id is shown as a copyable badge beside it.
    /// </summary>
    [Parameter] public string? TargetLabel { get; set; }

    /// <summary>False shows the pole and what is staged without any editing control.</summary>
    [Parameter] public bool CanEdit { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    /// <summary>Raised after changes were staged or discarded, with the target's view afterwards.</summary>
    [Parameter] public EventCallback<TargetOccupancyView> OnChanged { get; set; }

    /// <summary>The occupant organization's id is typed by hand: asked for, or there is no organization to pick from.</summary>
    private bool IsManualOrganization => _manualOrganizationRequested || _organizations.Count == 0;

    private string PoleLabel => LabelOf(TargetLabel) ?? LabelOf(_view?.PoleAlias) ?? L["common.unnamedAsset"];

    private bool CanSave => !_busy && _form is null && _draft is { IsEmpty: false, IsDirty: true } && _preview is not null;

    protected override async Task OnParametersSetAsync()
    {
        var key = $"{OrderId}\n{TargetId}";
        if (string.Equals(key, _loadedKey, StringComparison.Ordinal)) return;

        _loadedKey = key;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        (_view, _draft, _loadErrorKey, _actionErrorKey) = (null, null, null, null);
        CancelForm();

        try
        {
            Show(await Staging.GetAsync(OrderId, TargetId, Principal, _lifetime.Token));
            await LoadRepositoryOrganizationsAsync();
        }
        catch (OperationCanceledException)
        {
            // The component went away while loading.
        }
        catch (Exception ex)
        {
            _loadErrorKey = OccupancyEditorMessages.ErrorKey(ex);
        }
    }

    private void Show(TargetOccupancyView view)
    {
        _view = view;
        _draft = new OccupancyChangeDraft(view);
        RebuildOrganizations();
        Refresh();
    }

    /// <summary>The host's organizations, read once; a host without the repository, or a failed read, offers only the view's.</summary>
    private async Task LoadRepositoryOrganizationsAsync()
    {
        if (_repositoryOrganizationsLoaded) return;

        _repositoryOrganizationsLoaded = true;
        if (ServiceProvider.GetService<IOrganizationRepository>() is not { } repository) return;

        try
        {
            var organizations = await repository.GetAllAsync(_lifetime.Token);
            _repositoryOrganizations = organizations
                .Where(o => !string.IsNullOrWhiteSpace(o.Name))
                .GroupBy(o => o.Id)
                .ToDictionary(g => g.Key, g => g.First().Name);
            RebuildOrganizations();
        }
        catch (OperationCanceledException)
        {
            // The component went away while loading.
        }
        catch (Exception ex)
        {
            LogOrganizationsUnavailable(Logger, ex);
        }
    }

    private void RebuildOrganizations()
    {
        var names = new Dictionary<Guid, string>(_repositoryOrganizations);
        foreach (var (id, name) in _view?.OrganizationNames ?? new Dictionary<Guid, string>())
        {
            if (!string.IsNullOrWhiteSpace(name)) names[id] = name;
        }

        _organizations = [.. names
            .Select(n => new OrganizationOption(n.Key.ToString("D"), n.Value))
            .OrderBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase)];
    }

    private void Refresh()
    {
        if (_draft is null) return;

        _rows = _draft.Rows();
        _draft.TryPreview(out _preview, out _previewErrorKey);
    }

    // ── Row actions ───────────────────────────────────────────────────────────

    private void BeginAdd(OccupancyDraftRow row) => OpenForm(new OccupancyEntryForm(), row.Key, row.SlotIndex, adds: true, RowLabel(row));

    private void BeginAddBeyondRegulatedSlots() =>
        OpenForm(new OccupancyEntryForm(), rowKey: null, slotIndex: null, adds: true, L["occupancy.table.beyond"]);

    private void BeginEdit(OccupancyDraftRow row)
    {
        // A pending Add or Modify is edited from its own payload — also when the draft does not
        // apply at the moment, which is exactly when the user needs to correct it.
        var form = row.Change is { Kind: OccupancyChangeKind.Add or OccupancyChangeKind.Modify } pending
            ? OccupancyEntryForm.From(pending)
            : row.Current is { } entry ? OccupancyEntryForm.From(entry) : null;
        if (form is null) return;

        OpenForm(form, row.Key, row.SlotIndex, adds: false, RowLabel(row));
    }

    private void Remove(OccupancyDraftRow row) => Edit(draft => draft.Remove(row.Key));

    private void MarkUnidentified(OccupancyDraftRow row) => Edit(draft => draft.MarkUnidentified(row.Key));

    private void Undo(OccupancyDraftRow row) => Edit(draft => draft.Undo(row.Key));

    private void Reset()
    {
        if (_view is not null) Show(_view);
        CancelForm();
    }

    private void Edit(Action<OccupancyChangeDraft> change)
    {
        if (_draft is null) return;

        _actionErrorKey = null;
        change(_draft);
        Refresh();
    }

    // ── Entry form ────────────────────────────────────────────────────────────

    private void OpenForm(OccupancyEntryForm form, string? rowKey, int? slotIndex, bool adds, string label)
    {
        (_form, _formRowKey, _formSlotIndex, _formAdds, _formLabel) = (form, rowKey, slotIndex, adds, label);
        _formErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        _manualOrganizationRequested = false;
    }

    private void OnManualOrganizationChanged(ChangeEventArgs e)
    {
        _manualOrganizationRequested = e.Value is true;

        // Back to the picker: a typed value that is no organization id cannot be one of its options.
        if (!_manualOrganizationRequested && _form is { } form
            && !string.IsNullOrWhiteSpace(form.OccupantOrganizationId) && !Guid.TryParse(form.OccupantOrganizationId, out _))
        {
            form.OccupantOrganizationId = string.Empty;
        }
    }

    private void CancelForm()
    {
        (_form, _formRowKey, _formSlotIndex, _formAdds) = (null, null, null, false);
        _formErrors = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private void ApplyForm()
    {
        if (_form is not { } form || _draft is null) return;

        _formErrors = form.Validate(beyondRegulatedSlots: _formSlotIndex is null);
        if (_formErrors.Count > 0) return;

        var (rowKey, slotIndex, adds) = (_formRowKey, _formSlotIndex, _formAdds);
        Edit(draft =>
        {
            if (!adds && rowKey is not null) draft.SetEntry(rowKey, form);
            else if (slotIndex is { } slot) draft.AddToSlot(slot, form, Guid.NewGuid());
            else draft.AddBeyondRegulatedSlots(form, Guid.NewGuid());
        });
        CancelForm();
    }

    // ── Staging ───────────────────────────────────────────────────────────────

    private Task SaveAsync() => _draft is { } draft
        ? RunAsync(async ct => Show(await Staging.StageAsync(OrderId, TargetId, draft.Changes, Principal, ct)))
        : Task.CompletedTask;

    private Task DiscardAsync() => RunAsync(async ct =>
    {
        await Staging.DiscardAsync(OrderId, TargetId, Principal, ct);
        Show(await Staging.GetAsync(OrderId, TargetId, Principal, ct));
    });

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy) return;

        (_busy, _actionErrorKey) = (true, null);
        try
        {
            await action(_lifetime.Token);
            if (_view is not null) await OnChanged.InvokeAsync(_view);
        }
        catch (OperationCanceledException)
        {
            // The component went away mid-request.
        }
        catch (Exception ex)
        {
            _actionErrorKey = OccupancyEditorMessages.ErrorKey(ex);
        }
        finally
        {
            _busy = false;
        }
    }

    private Task CloseAsync() => OnClose.InvokeAsync();

    // ── Markup helpers ────────────────────────────────────────────────────────

    private string Id(string name) => $"{_idPrefix}-{name}";

    /// <summary>The organization's resolved name; null when neither the view nor the host's repository names it.</summary>
    private string? OrganizationName(Guid organizationId) =>
        _view?.OrganizationNames?.TryGetValue(organizationId, out var name) == true && !string.IsNullOrWhiteSpace(name) ? name
        : _repositoryOrganizations.TryGetValue(organizationId, out var known) ? known
        : null;

    /// <summary>
    /// The picker's options: the known organizations, plus the form's current organization under
    /// <c>common.unknownOrganization</c> when it is one nobody names, so it stays selected without showing its id.
    /// </summary>
    private IReadOnlyList<OrganizationOption> OrganizationOptions(string current)
    {
        if (!Guid.TryParse(current, out var currentId)) return _organizations;

        var value = currentId.ToString("D");
        if (_organizations.Any(o => string.Equals(o.Id, value, StringComparison.OrdinalIgnoreCase))) return _organizations;

        return [.. _organizations, new OrganizationOption(current, L["common.unknownOrganization"])];
    }

    /// <summary>The label, unless it is blank or a raw identifier (a GUID, or the pole's feature id).</summary>
    private string? LabelOf(string? label) =>
        string.IsNullOrWhiteSpace(label)
        || Guid.TryParse(label, out _)
        || string.Equals(label.Trim(), _view?.PoleFeatureId?.Trim(), StringComparison.OrdinalIgnoreCase)
            ? null
            : label;

    private string RowLabel(OccupancyDraftRow row) => row.SlotIndex is { } slotIndex
        ? L.GetString("occupancy.table.slotNumber", slotIndex)
        : L["occupancy.table.beyond"];

    private string? Invalid(string field) => _formErrors.ContainsKey(field) ? "is-invalid" : null;

    private string? AriaInvalid(string field) => _formErrors.ContainsKey(field) ? "true" : null;

    /// <summary>The ids describing a field: its error, when it has one, and its hint, when it has one.</summary>
    private string? DescribedBy(string field, string? hint = null)
    {
        var ids = new List<string>(2);
        if (_formErrors.ContainsKey(field)) ids.Add(Id($"{field}-error"));
        if (hint is not null) ids.Add(Id(hint));
        return ids.Count == 0 ? null : string.Join(' ', ids);
    }

    private RenderFragment? FieldError(string field) => _formErrors.TryGetValue(field, out var messageKey)
        ? builder =>
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "id", Id($"{field}-error"));
            builder.AddAttribute(2, "class", "invalid-feedback d-block");
            builder.AddContent(3, L[messageKey]);
            builder.CloseElement();
        }
        : null;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        }

        base.Dispose(disposing);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The host's organizations could not be loaded; the occupant picker offers the view's only")]
    private static partial void LogOrganizationsUnavailable(ILogger logger, Exception ex);

    private sealed record OrganizationOption(string Id, string Label);
}
