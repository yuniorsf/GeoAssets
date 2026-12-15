using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using GeoAssets.IpBilling.UI.Components;
using Xunit;

namespace GeoAssets.Shared.Tests.Localization;

/// <summary>
/// XD01-686: every key the IP-billing screens render — each literal <c>L["…"]</c> and <c>L.GetString("…", …)</c> key of
/// every <c>.razor</c> and <c>.cs</c> file (and each key it declares as a <c>…Key</c> constant) of <c>ipbilling/GeoAssets.IpBilling.UI</c>, the new município, duplicate-número
/// and error-sanitization texts included — is translated in English, Spanish and Portuguese (the IP-billing UI reads the
/// shared <c>apps/GeoAssets.Shared/wwwroot/i18n</c> files).
/// </summary>
public sealed partial class IpBillingUiKeysTests
{
    private const string UiProject = "ipbilling/GeoAssets.IpBilling.UI";

    /// <summary>The keys this ticket's screens must render, whether or not a scan finds them.</summary>
    private static readonly string[] RequiredKeys =
    [
        "common.unknownMunicipio",
        "common.copyId",
        "common.copyIdTooltip",
        "common.copied",
        IpBillingErrorText.NotFoundKey,
        OficioUploadPanel.DuplicateNumeroKey,
        OficioUploadPanel.AnotherOrderKey,
    ];

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("pt")]
    public void EveryLiteralKey_OfTheIpBillingUi_IsTranslated(string language)
    {
        var root = RepositoryRoot();
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "apps", "GeoAssets.Shared", "wwwroot", "i18n", $"{language}.json")));

        var keys = UiFiles(root)
            .SelectMany(file => KeysOf(File.ReadAllText(file)))
            .Concat(RequiredKeys)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var missing = keys
            .Where(key => !document.RootElement.TryGetProperty(key, out var value) || string.IsNullOrWhiteSpace(value.GetString()))
            .ToList();
        missing.Should().BeEmpty("{0} must translate every key the IP-billing screens render", language);
    }

    [Fact]
    public void TheScan_FindsTheIpBillingScreensAndTheirKeys()
    {
        var root = RepositoryRoot();
        var files = UiFiles(root);

        files.Should().Contain(f => f.EndsWith("OficioUploadPanel.razor", StringComparison.Ordinal));
        files.Should().Contain(f => f.EndsWith("FaturamentoLedgerTable.razor", StringComparison.Ordinal));
        files.SelectMany(file => KeysOf(File.ReadAllText(file)))
            .Distinct(StringComparer.Ordinal)
            .Should().HaveCountGreaterThan(100, "the IP-billing screens render well over a hundred literal keys");
    }

    /// <summary>A file's literal <c>L[…]</c>/<c>L.GetString(…)</c> keys and the keys it declares as <c>…Key</c> constants.</summary>
    private static IEnumerable<string> KeysOf(string source) =>
        LiteralKey().Matches(source).Concat(KeyConstant().Matches(source)).Select(m => m.Groups["key"].Value);

    private static List<string> UiFiles(string root)
    {
        var directory = Path.Combine(root, UiProject);
        var separator = Path.DirectorySeparatorChar;
        return [.. Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                && !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];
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

    [GeneratedRegex(@"\bconst\s+string\s+\w*Key\s*=\s*""(?<key>[A-Za-z0-9_]+\.[A-Za-z0-9_.]+)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 5000)]
    private static partial Regex KeyConstant();
}
