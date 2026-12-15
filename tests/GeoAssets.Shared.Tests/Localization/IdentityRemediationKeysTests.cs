using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace GeoAssets.Shared.Tests.Localization;

/// <summary>XD01-684: every key the identity remediation renders is translated in English, Spanish and Portuguese.</summary>
public sealed class IdentityRemediationKeysTests
{
    private static readonly string[] Keys =
    [
        "serviceOrders.dispatch.target",
        "serviceOrders.dispatch.pickPlaceholder",
        "serviceOrders.dispatch.manualId",
        "serviceOrders.dispatch.loadFailed",
        "serviceOrders.dispatch.noCandidates",
        "serviceOrders.dispatch.unknownGroup",
        "admin.contractorAccess.grantedBy",
        "admin.contractorAccess.unnamedScope",
        "admin.contractorAccess.grantForm.noScope",
        "admin.contractorAccess.grantForm.otherScope",
        "admin.contractorAccess.grantForm.scopeId",
        "admin.contractorAccess.grantForm.unknownOrderType",
        "admin.contractorAccess.grantForm.orderTypesPickHint",
        "admin.issuedGrant.scopeName",
        "assets.unknownAssetType",
        "compliance.serviceCategory.EmergencyRestoration",
        "compliance.serviceCategory.UrgentReconnection",
        "compliance.serviceCategory.SurgeInspection",
        "compliance.serviceCategory.MmgdSurvey",
        "compliance.serviceCategory.IsapLeak",
    ];

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("pt")]
    public void EveryKey_IsTranslated(string language)
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "GeoAssets.sln"))) root = Path.GetDirectoryName(root);
        root.Should().NotBeNull("the repository root holds GeoAssets.sln");

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!, "apps", "GeoAssets.Shared", "wwwroot", "i18n", $"{language}.json")));

        foreach (var key in Keys)
        {
            document.RootElement.TryGetProperty(key, out var value).Should().BeTrue($"{language} lacks {key}");
            value.GetString().Should().NotBeNullOrWhiteSpace($"{language}'s {key} is blank");
        }
    }
}
