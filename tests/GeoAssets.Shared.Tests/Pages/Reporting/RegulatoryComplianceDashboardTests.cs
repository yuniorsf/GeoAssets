using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Pages.Reporting;
using GeoAssets.Shared.Tests.Components.FieldWork;
using GeoAssets.Shared.Tests.TestSupport;
using GeoAssets.Workflow.SlaGuard;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Pages.Reporting;

/// <summary>
/// XD01-684 — <see cref="RegulatoryComplianceDashboard"/> shows each SLA service category by its localized name
/// (<c>compliance.serviceCategory.{key}</c>), the raw key only where no translation exists, and never a raw order id.
/// </summary>
public sealed class RegulatoryComplianceDashboardTests : BunitContext
{
    private const string NamedOrder = "c6d7e8f9-a0b1-4c2d-8e3f-4a5b6c7d8e9f";
    private const string UntitledOrder = "d7e8f9a0-b1c2-4d3e-9f4a-5b6c7d8e9fa0";

    private static readonly DateTimeOffset Deadline = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Translates the keys it holds; answers any other key with the key itself, as the real localizer does.</summary>
    private sealed class TranslatingLocalizer(Dictionary<string, string> translations) : IJsonStringLocalizer
    {
        public string this[string key] => translations.TryGetValue(key, out var value) ? value : key;
        public string GetString(string key, params object[] args) => args.Length == 0 ? this[key] : $"{this[key]}[{string.Join(", ", args)}]";
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    private sealed class FixedBreaches(SlaBreachSummary summary) : ISlaBreachQueryService
    {
        public Task<SlaBreachSummary> GetLiveSummaryAsync(CancellationToken ct = default) => Task.FromResult(summary);
    }

    public RegulatoryComplianceDashboardTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new TranslatingLocalizer(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["compliance.serviceCategory.EmergencyRestoration"] = "Emergency restoration",
            ["compliance.serviceCategory.UrgentReconnection"] = "Urgent reconnection",
        }));
        Services.AddSingleton<IGeoAuthorizationService>(new PermissionsOnly("serviceorders:read"));
        Services.AddIdBadgeServices();
    }

    private static SlaBreachSummary Summary() => new(
        IsEngineConfigured: true,
        TotalBreaches: 4,
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["EmergencyRestoration"] = 2,
            ["UrgentReconnection"] = 1,
            ["LegacyCategory"] = 1,
        },
        [
            new SlaBreachEvent(NamedOrder, "EmergencyRestoration", "Urban", Deadline, Deadline.AddHours(3))
            {
                OrderTitle = "Restore feeder 12",
                OrganizationName = "COELBA",
            },
            new SlaBreachEvent(UntitledOrder, "UrgentReconnection", "Rural", Deadline, Deadline.AddHours(1)),
        ]);

    private IRenderedComponent<RegulatoryComplianceDashboard> RenderDashboard(SlaBreachSummary summary)
    {
        Services.AddSingleton<ISlaBreachQueryService>(new FixedBreaches(summary));
        return Render<RegulatoryComplianceDashboard>();
    }

    [Fact]
    public void Categories_AreTheirLocalizedNames_TheRawKeyOnlyWithoutATranslation()
    {
        var cut = RenderDashboard(Summary());

        var categories = cut.FindAll("table")[0].QuerySelectorAll("tbody tr").Select(r => r.QuerySelector("td")!.TextContent.Trim()).ToList();
        categories.Should().Contain(new[] { "Emergency restoration", "Urgent reconnection", "LegacyCategory" });
        categories.Should().NotContain(new[] { "EmergencyRestoration", "UrgentReconnection" });
        categories.Should().NotContain(c => c.StartsWith("compliance.serviceCategory.", StringComparison.Ordinal));
    }

    [Fact]
    public void NoRawOrderId_ReachesTheVisibleText()
    {
        var cut = RenderDashboard(Summary());

        cut.ShouldShowNoRawGuid();
    }
}
