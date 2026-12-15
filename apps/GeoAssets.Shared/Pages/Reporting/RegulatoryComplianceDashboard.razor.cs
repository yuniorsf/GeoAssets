using GeoAssets.Workflow.SlaGuard;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Pages.Reporting;

public partial class RegulatoryComplianceDashboard
{
    [Inject] private ILogger<RegulatoryComplianceDashboard> Logger { get; set; } = null!;
    [Inject] private ISlaBreachQueryService BreachQuery { get; set; } = null!;

    private bool? _authorized;
    private SlaBreachSummary? _summary;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            _authorized = await AuthService.HasPermissionAsync("serviceorders:read");
        }
        catch (Exception ex)
        {
            // Fail closed: if the authorization check itself can't be answered (e.g. the
            // identity backend is unreachable), don't show reporting data.
            Logger.LogWarning(ex, "Failed to resolve authorization");
            _authorized = false;
            return;
        }

        if (_authorized == true)
        {
            _summary = await BreachQuery.GetLiveSummaryAsync();
        }
    }

    /// <summary>
    /// A service category's localized name (<c>compliance.serviceCategory.{category}</c>, XD01-684); the category itself when
    /// no translation names it, as for a category a configured matrix adds.
    /// </summary>
    private string CategoryName(string category)
    {
        var key = $"compliance.serviceCategory.{category}";
        var name = L[key];
        return string.IsNullOrWhiteSpace(name) || string.Equals(name, key, StringComparison.Ordinal) ? category : name;
    }
}
