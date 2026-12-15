using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace GeoAssets.Shared.Tests.Localization;

/// <summary>
/// XD01-685: every key the remediated NeutralOperator and MAUI field screens render — their literal <c>L["…"]</c> and
/// <c>L.GetString("…", …)</c> keys, the new fallbacks and pickers included — is translated in English, Spanish and
/// Portuguese (the vertical UI and the MAUI app read the shared <c>apps/GeoAssets.Shared/wwwroot/i18n</c> files).
/// </summary>
public sealed partial class VerticalMobileIdentityKeysTests
{
    private static readonly string[] Files =
    [
        "verticals/NeutralOperator/GeoAssets.NeutralOperator.UI/Components/ServiceOrders/OccupancyChangeEditor.razor",
        "verticals/NeutralOperator/GeoAssets.NeutralOperator.UI/Components/ServiceOrders/OccupancyChangeEditor.razor.cs",
        "verticals/NeutralOperator/GeoAssets.NeutralOperator.UI/Components/ServiceOrders/SharedUseDispatchDialog.razor",
        "verticals/NeutralOperator/GeoAssets.NeutralOperator.UI/Components/ServiceOrders/SharedUseDispatchDialog.razor.cs",
        "verticals/NeutralOperator/GeoAssets.NeutralOperator.UI/Components/ServiceOrders/OrderTargetOccupancyPanel.razor",
        "verticals/NeutralOperator/GeoAssets.NeutralOperator.UI/Components/ServiceOrders/OrderTargetOccupancyPanel.razor.cs",
        "verticals/NeutralOperator/GeoAssets.NeutralOperator.UI/Pages/Isp/TenantPortal.razor",
        "verticals/NeutralOperator/GeoAssets.NeutralOperator.UI/Pages/Isp/TenantPortal.razor.cs",
        "apps/GeoAssets.MAUI/Pages/FieldWorkExecution.razor",
        "apps/GeoAssets.MAUI/Pages/PoleCensusInspection.razor",
    ];

    /// <summary>The keys this ticket's screens must render, whether or not a scan finds them.</summary>
    private static readonly string[] RequiredKeys =
    [
        "common.unknownOrganization",
        "common.otherOrganization",
        "common.unnamedAsset",
        "occupancy.cable.unlabeled",
        "occupancy.organization.manualId",
        "isp.tenantPortal.flaggedNotices.untitled",
    ];

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("pt")]
    public void EveryLiteralKey_OfTheRemediatedScreens_IsTranslated(string language)
    {
        var root = RepositoryRoot();
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "apps", "GeoAssets.Shared", "wwwroot", "i18n", $"{language}.json")));

        var keys = Files
            .SelectMany(file => LiteralKey().Matches(File.ReadAllText(Path.Combine(root, file))).Select(m => m.Groups["key"].Value))
            .Concat(RequiredKeys)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var missing = keys
            .Where(key => !document.RootElement.TryGetProperty(key, out var value) || string.IsNullOrWhiteSpace(value.GetString()))
            .ToList();
        missing.Should().BeEmpty("{0} must translate every key the remediated screens render", language);
    }

    private static string RepositoryRoot()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "GeoAssets.sln"))) root = Path.GetDirectoryName(root);
        root.Should().NotBeNull("the repository root holds GeoAssets.sln");
        return root!;
    }

    [GeneratedRegex(@"\bL(?:\[|\.GetString\()""(?<key>[A-Za-z0-9_.]+)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 5000)]
    private static partial Regex LiteralKey();
}
