using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using GeoAssets.Shared.Components.Map;
using GeoAssets.Shared.Interfaces;
using Xunit;

namespace GeoAssets.Shared.Tests.Localization;

/// <summary>
/// XD01-687: every key the map tool bar renders — the new <c>map.tools.*</c> keys, the draw and selection keys it reuses
/// from the two bars it replaces, each literal <c>L["…"]</c>/<c>L.GetString("…", …)</c> key of its own files and each key
/// <see cref="MapToolBarLogic"/> hands out — is translated in English, Spanish and Portuguese, and the
/// <c>map.tools.*</c> keys are the same set in all three.
/// </summary>
public sealed partial class MapToolBarKeysTests
{
    private static readonly string[] NewKeys =
    [
        "map.tools.toolbar", "map.tools.navigate", "map.tools.select", "map.tools.draw", "map.tools.selectMenu",
        "map.tools.drawMenu", "map.tools.shortcut", "map.tools.draw.recent", "map.tools.draw.points",
        "map.tools.draw.lines", "map.tools.draw.polygons", "map.tools.draw.anyGeometry", "map.tools.draw.withoutType",
        "map.tools.draw.hint.point", "map.tools.draw.hint.line", "map.tools.draw.hint.polygon",
        "map.tools.draw.disabled.readOnlyEntry", "map.tools.draw.disabled.noWriteAccess",
        "map.tools.draw.disabled.noPermission", "map.tools.announce.navigate", "map.tools.announce.select",
        "map.tools.announce.draw",
    ];

    private static readonly string[] ReusedKeys =
    [
        "draw.typeSearch", "draw.anyGeometryHint", "draw.cancel", "map.draw.point", "map.draw.line", "map.draw.polygon",
        "map.select.click", "map.select.click.title", "map.select.box", "map.select.box.title", "map.select.fence",
        "map.select.fence.title", "map.select.clear", "map.select.clear.title", "map.select.createOrder",
        "map.select.createOrder.title", "map.select.resolving", "map.select.notice.dismiss",
    ];

    private static IEnumerable<string> LogicKeys() =>
        new[] { 0, 1, 2 }.Select(MapToolBarLogic.CountKey)
            .Concat(Enum.GetValues<MapSelectionNoticeKind>().Select(MapToolBarLogic.NoticeKey))
            .Concat(Enum.GetValues<MapDrawDisabledReason>().Select(MapToolBarLogic.DrawDisabledKey));

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("pt")]
    public void EveryKeyTheToolBarUses_IsTranslated(string language)
    {
        var root = RepositoryRoot();
        var strings = Load(root, language);

        var keys = NewKeys.Concat(ReusedKeys).Concat(LogicKeys())
            .Concat(ToolBarFiles(root).SelectMany(file => KeysOf(File.ReadAllText(file))))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var missing = keys.Where(key => !strings.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value)).ToList();
        missing.Should().BeEmpty("{0}.json must translate every key the map tool bar renders", language);
    }

    [Fact]
    public void TheScan_FindsTheToolBarAndItsKeys()
    {
        var root = RepositoryRoot();
        var files = ToolBarFiles(root);

        files.Should().Contain(f => f.EndsWith("MapToolBar.razor", StringComparison.Ordinal));
        files.SelectMany(file => KeysOf(File.ReadAllText(file))).Distinct(StringComparer.Ordinal)
            .Should().Contain("map.tools.navigate", "the bar renders its Navigate segment's label");
    }

    [Fact]
    public void MapToolsKeys_AreTheSameSetInAllThreeLanguages()
    {
        var root = RepositoryRoot();
        static string[] ToolsKeys(Dictionary<string, string> strings) =>
            [.. strings.Keys.Where(k => k.StartsWith("map.tools.", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

        var english = ToolsKeys(Load(root, "en"));

        english.Should().Contain(NewKeys);
        ToolsKeys(Load(root, "es")).Should().Equal(english);
        ToolsKeys(Load(root, "pt")).Should().Equal(english);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("pt")]
    public void FormattedMessages_KeepTheirPlaceholders(string language)
    {
        var strings = Load(RepositoryRoot(), language);

        strings["map.tools.shortcut"].Should().Contain("{0}").And.Contain("{1}");
        strings["map.tools.announce.select"].Should().Contain("{0}");
        strings["map.tools.announce.draw"].Should().Contain("{0}");
        strings["map.select.count.many"].Should().Contain("{0}");
        strings["map.select.notice.overflow"].Should().Contain("{0}").And.Contain("{1}");
        strings["map.select.notice.tooLarge"].Should().Contain("{1}");
    }

    private static Dictionary<string, string> Load(string root, string language) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(root, "apps", "GeoAssets.Shared", "wwwroot", "i18n", $"{language}.json")))!;

    private static IEnumerable<string> KeysOf(string source) =>
        LiteralKey().Matches(source).Select(m => m.Groups["key"].Value);

    /// <summary>The bar's own markup and code-behind, and the pure helpers it renders through.</summary>
    private static List<string> ToolBarFiles(string root)
    {
        var directory = Path.Combine(root, "apps", "GeoAssets.Shared", "Components", "Map");
        return [.. Directory.EnumerateFiles(directory)
            .Where(f => Path.GetFileName(f).StartsWith("MapToolBar", StringComparison.Ordinal)
                || Path.GetFileName(f).StartsWith("MapDraw", StringComparison.Ordinal)
                || Path.GetFileName(f).StartsWith("MapTool", StringComparison.Ordinal))
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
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
}
