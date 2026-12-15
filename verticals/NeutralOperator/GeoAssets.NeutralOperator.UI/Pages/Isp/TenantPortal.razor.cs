using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.NeutralOperator.Application;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.NeutralOperator.UI.Pages.Isp;

/// <summary>
/// The tenant ISP's portal: its attachment requests and the clandestine notices flagged against it.
///
/// XD01-685: poles and notices show as people know them — the pole's name (from the host's <see cref="IAssetProvider"/>,
/// or as it was picked) and the notice's title, each with its id as a copyable badge — and a request's pole is picked by
/// name from a search over the host's features and the poles the page already knows; typing the pole's id stays
/// available, and is the only way when there is nothing to search.
/// </summary>
public partial class TenantPortal
{
    private const int MinPoleSearchLength = 2;
    private const int MaxPoleCandidates = 20;

    [Inject] private ITenantPortalRestClient Client { get; set; } = null!;
    [Inject] private IServiceProvider ServiceProvider { get; set; } = null!;
    [Inject] private ILogger<TenantPortal> Logger { get; set; } = null!;

    private IReadOnlyList<ServiceOrder> _attachmentRequests = [];
    private IReadOnlyList<ServiceOrder> _flaggedNotices = [];
    private string _newRequestPoleFeatureId = string.Empty;
    private string _newRequestDescription = string.Empty;
    private bool _submittingRequest;
    private string? _disputingOrderId;
    private string _disputeEvidenceReference = string.Empty;
    private string? _loadError;

    private IAssetProvider? _poles;
    private readonly Dictionary<string, string?> _poleLabels = new(StringComparer.Ordinal);
    private string _poleSearch = string.Empty;
    private int _poleSearchVersion;
    private bool _poleSearchFailed;
    private IReadOnlyList<PoleOption> _poleCandidates = [];
    private PoleOption? _selectedPole;
    private bool _manualPoleRequested;

    /// <summary>There are poles to pick from: the host's features, or the poles of the caller's requests.</summary>
    private bool HasPoleSource => _poles is not null || _poleLabels.Count > 0;

    /// <summary>The pole's id is typed by hand: asked for, or there is nothing to pick from.</summary>
    private bool IsManualPole => _manualPoleRequested || !HasPoleSource;

    private bool IsPoleSearchLongEnough => _poleSearch.Trim().Length >= MinPoleSearchLength;

    protected override Task OnInitializedAsync()
    {
        _poles = ServiceProvider.GetService<IAssetProvider>();
        return LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            _attachmentRequests = await Client.GetMyAttachmentRequestsAsync();
            _flaggedNotices = await Client.GetFlaggedNoticesAsync();
            _loadError = null;
            RememberRequestPoles();
        }
        catch (Exception ex)
        {
            _loadError = ex.Message;
        }
    }

    private async Task SubmitAttachmentRequestAsync()
    {
        if (string.IsNullOrWhiteSpace(_newRequestPoleFeatureId)) return;

        _submittingRequest = true;
        try
        {
            await Client.SubmitAttachmentRequestAsync(_newRequestPoleFeatureId, _newRequestDescription);
            _newRequestPoleFeatureId = string.Empty;
            _newRequestDescription = string.Empty;
            ClearPole();
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _loadError = ex.Message;
        }
        finally
        {
            _submittingRequest = false;
        }
    }

    private async Task SubmitDisputeAsync()
    {
        if (_disputingOrderId is null || string.IsNullOrWhiteSpace(_disputeEvidenceReference)) return;

        try
        {
            await Client.SubmitDisputeAsync(_disputingOrderId, _disputeEvidenceReference);
            _disputingOrderId = null;
            _disputeEvidenceReference = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _loadError = ex.Message;
        }
    }

    // ── Pole picker ───────────────────────────────────────────────────────────

    private async Task SearchPolesAsync()
    {
        var version = ++_poleSearchVersion;
        _poleSearchFailed = false;
        var text = _poleSearch.Trim();
        if (text.Length < MinPoleSearchLength)
        {
            _poleCandidates = [];
            return;
        }

        var candidates = KnownPolesMatching(text);
        try
        {
            if (_poles is { } poles)
            {
                var page = await poles.GetPageAsync(new AssetQuery { SearchText = text, Take = MaxPoleCandidates });
                if (version != _poleSearchVersion) return;
                candidates.AddRange(page.Items.Select(f => new PoleOption(f.Id, LabelOf(f.Properties.Name, f.Id))));
            }
        }
        catch (Exception ex)
        {
            if (version != _poleSearchVersion) return;
            LogPoleSearchFailed(Logger, ex);
            _poleSearchFailed = candidates.Count == 0;
        }

        _poleCandidates = [.. candidates.DistinctBy(c => c.Id, StringComparer.Ordinal).Take(MaxPoleCandidates)];
    }

    private List<PoleOption> KnownPolesMatching(string text) =>
    [
        .. _poleLabels
            .Where(p => string.Equals(p.Key, text, StringComparison.OrdinalIgnoreCase)
                || (p.Value is { } label && label.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
            .Select(p => new PoleOption(p.Key, p.Value)),
    ];

    private void PickPole(PoleOption pole)
    {
        _selectedPole = pole;
        _newRequestPoleFeatureId = pole.Id;
        _poleLabels[pole.Id] = pole.Label;
        (_poleSearch, _poleCandidates, _poleSearchFailed) = (string.Empty, [], false);
    }

    private void ClearPole()
    {
        _selectedPole = null;
        _newRequestPoleFeatureId = string.Empty;
    }

    private void OnManualPoleChanged(ChangeEventArgs e)
    {
        _manualPoleRequested = e.Value is true;
        ClearPole();
        (_poleSearch, _poleCandidates, _poleSearchFailed) = (string.Empty, [], false);
    }

    // ── Labels ────────────────────────────────────────────────────────────────

    private static string? PoleIdOf(ServiceOrder request) =>
        request.Attributes.GetValueOrDefault(TenantAttachmentRequestOrderTypes.PoleFeatureIdAttribute) is { } poleId
        && !string.IsNullOrWhiteSpace(poleId)
            ? poleId
            : null;

    /// <summary>Each request's pole, named by the host's features when they hold it (a label already known is kept).</summary>
    private void RememberRequestPoles()
    {
        foreach (var poleId in _attachmentRequests.Select(PoleIdOf).OfType<string>())
        {
            if (_poleLabels.TryGetValue(poleId, out var known) && known is not null) continue;

            _poleLabels[poleId] = FindPoleLabel(poleId);
        }
    }

    private string? FindPoleLabel(string poleId)
    {
        try
        {
            return _poles?.GetById(poleId) is { } feature ? LabelOf(feature.Properties.Name, feature.Id) : null;
        }
        catch (Exception ex)
        {
            LogPoleLabelUnavailable(Logger, ex);
            return null;
        }
    }

    private string? PoleLabelOf(string poleId) => _poleLabels.GetValueOrDefault(poleId);

    /// <summary>The feature's name, unless it is blank or a raw identifier.</summary>
    private static string? LabelOf(string? name, string id) =>
        string.IsNullOrWhiteSpace(name) || Guid.TryParse(name, out _) || string.Equals(name.Trim(), id, StringComparison.OrdinalIgnoreCase)
            ? null
            : name;

    [LoggerMessage(Level = LogLevel.Warning, Message = "The pole search for an attachment request failed")]
    private static partial void LogPoleSearchFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The name of an attachment request's pole could not be read")]
    private static partial void LogPoleLabelUnavailable(ILogger logger, Exception ex);

    private sealed record PoleOption(string Id, string? Label);
}
