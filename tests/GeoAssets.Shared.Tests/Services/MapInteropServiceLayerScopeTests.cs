using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerScope;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.JSInterop;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-503 — <see cref="MapInteropService.ApplyProjectLayerScopeAsync"/>: the scope is kept per map and styles the
/// features rendered on it afterwards (under the active provider's tenant domain), is sent to
/// <c>GeoAssetsMapLibre.applyProjectLayerScope</c> in MapLibre mode only, and is dropped with the map.
/// </summary>
public sealed class MapInteropServiceLayerScopeTests
{
    private const string Div = "map1";
    private static readonly AssetType Type = new() { Id = Guid.NewGuid(), Color = "#aa0000" };

    // Blazor's IJSRuntime serializes its arguments with the web defaults (camelCase).
    private static readonly JsonSerializerOptions JsInteropJson = new(JsonSerializerDefaults.Web);

    private sealed class RecordingJsRuntime : IJSRuntime
    {
        public List<(string Identifier, object?[] Args)> Calls { get; } = [];

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Calls.Add((identifier, args ?? []));
            return ValueTask.FromResult(default(TValue)!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public object?[] Last(string identifier) => Calls.Last(c => string.Equals(c.Identifier, identifier, StringComparison.Ordinal)).Args;
    }

    /// <summary>The provider of a distributor silo (<see cref="IRemoteAssetProvider.TenantDomain"/>) over a <see cref="TestAssetProvider"/>.</summary>
    internal interface ISiloAssetProvider : IAssetProvider, IRemoteAssetProvider;

    /// <summary>Forwards every <see cref="IAssetProvider"/> member to <see cref="Inner"/> and answers <see cref="Domain"/> as the tenant domain.</summary>
    internal class SiloProviderProxy : DispatchProxy
    {
        public IAssetProvider Inner { get; set; } = null!;
        public string? Domain { get; set; }

        public static IAssetProvider Over(IAssetProvider inner, string domain)
        {
            var proxy = Create<ISiloAssetProvider, SiloProviderProxy>();
            var self = (SiloProviderProxy)(object)proxy;
            self.Inner = inner;
            self.Domain = domain;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.DeclaringType == typeof(IRemoteAssetProvider))
                return string.Equals(targetMethod.Name, "get_TenantDomain", StringComparison.Ordinal) ? Domain : null;
            return targetMethod.Invoke(Inner, args);
        }
    }

    // DispatchProxy needs an unsealed base; this is the only subtype of SiloProviderProxy in the assembly.
    private sealed class SiloProviderProxyDerived : SiloProviderProxy;

    private static MapInteropService Sut(RecordingJsRuntime js, IAssetProvider repo, MapRenderMode mode = MapRenderMode.Leaflet, IProviderPool? pool = null) =>
        new(js, repo, Options.Create(new MapInteropOptions { RenderMode = mode }), new FakeTimeProvider(), pool: pool);

    private static TestAssetProvider RepoWithType()
    {
        var repo = new TestAssetProvider();
        repo.AddAssetType(Type);
        return repo;
    }

    private static GeoFeature Feature(string id = "f1") => new() { Id = id, Properties = { AssetTypeId = Type.Id.ToString() } };

    private static ProjectLayerScope ColorScope(string color, string? tenantDomain = null) => new()
    {
        Overrides =
        [
            new ProjectLayerOverride
            {
                TenantDomain = tenantDomain, LayerId = Type.Id, Visible = true, Style = new ProjectStyleOverride { Color = color },
            },
        ],
    };

    private static LayerStyleOptions? RenderedStyle(RecordingJsRuntime js) => (LayerStyleOptions?)js.Last("GeoAssets.renderFeature")[3];

    // ── Leaflet modes ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Leaflet_ApplyingAScope_CallsNoJs()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, RepoWithType());

        await sut.ApplyProjectLayerScopeAsync(Div, ColorScope("#ff0000"));
        await sut.ApplyProjectLayerScopeAsync(Div, null);

        js.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Leaflet_TheAppliedScope_StylesTheFeaturesRenderedAfterwards_OnThatMapOnly()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, RepoWithType());

        await sut.RenderFeatureAsync(Div, Feature());
        RenderedStyle(js).Should().BeNull("no layer and no scope style it");

        await sut.ApplyProjectLayerScopeAsync(Div, ColorScope("#ff0000"));
        await sut.RenderFeatureAsync(Div, Feature());
        RenderedStyle(js)!.Color.Should().Be("#ff0000");

        await sut.RenderFeatureAsync("map2", Feature());
        RenderedStyle(js).Should().BeNull("another map has no scope");
    }

    [Fact]
    public async Task Leaflet_ANewScope_ReplacesTheOld_AndNullRemovesIt()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, RepoWithType());

        await sut.ApplyProjectLayerScopeAsync(Div, ColorScope("#ff0000"));
        await sut.ApplyProjectLayerScopeAsync(Div, ColorScope("#00ff00"));
        await sut.RenderFeatureAsync(Div, Feature());
        RenderedStyle(js)!.Color.Should().Be("#00ff00");

        await sut.ApplyProjectLayerScopeAsync(Div, null);
        await sut.RenderFeatureAsync(Div, Feature());
        RenderedStyle(js).Should().BeNull();
    }

    [Fact]
    public async Task DestroyMapAsync_DropsTheMapsScope()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, RepoWithType());
        await sut.ApplyProjectLayerScopeAsync(Div, ColorScope("#ff0000"));

        await sut.DestroyMapAsync(Div);
        await sut.RenderFeatureAsync(Div, Feature());

        RenderedStyle(js).Should().BeNull("a map initialized again under the same div id starts without the old scope");
    }

    [Fact]
    public async Task Leaflet_TheScopeStylesEveryRenderPath()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, RepoWithType());
        await sut.ApplyProjectLayerScopeAsync(Div, ColorScope("#ff0000"));
        var raw = JsonSerializer.Serialize(new[] { new { id = "r1", type = "Feature", properties = new { assetTypeId = Type.Id.ToString() } } });

        await sut.RenderAllFeaturesAsync(Div, [Feature("a")]);
        ((Dictionary<string, LayerStyleOptions>?)js.Last("GeoAssets.renderFeatureBatch")[3])!["a"].Color.Should().Be("#ff0000");

        await sut.RenderFeatureBatchRawJsonAsync(Div, raw);
        ((Dictionary<string, LayerStyleOptions>?)js.Last("GeoAssets.renderFeatureBatch")[3])!["r1"].Color.Should().Be("#ff0000",
            "a provider with no layer is styled too once a scope applies");

        using var doc = JsonDocument.Parse(raw);
        await sut.RenderFeatureBatchAsync(Div, [.. doc.RootElement.EnumerateArray()]);
        ((Dictionary<string, LayerStyleOptions>?)js.Last("GeoAssets.renderFeatureBatch")[3])!["r1"].Color.Should().Be("#ff0000");
    }

    [Fact]
    public async Task Leaflet_RawRenders_WithoutLayersOrScope_SendNoStyleMap()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, RepoWithType());
        var raw = JsonSerializer.Serialize(new[] { new { id = "r1", type = "Feature", properties = new { assetTypeId = Type.Id.ToString() } } });

        await sut.RenderFeatureBatchRawJsonAsync(Div, raw);

        js.Last("GeoAssets.renderFeatureBatch")[3].Should().BeNull();
    }

    [Fact]
    public async Task TheScope_AppliesUnderTheActiveProvidersTenantDomain_Only()
    {
        var js = new RecordingJsRuntime();
        var silo = SiloProviderProxy.Over(RepoWithType(), "coelba.local");
        await using var sut = Sut(js, silo);

        await sut.ApplyProjectLayerScopeAsync(Div, ColorScope("#ff0000"));
        await sut.RenderFeatureAsync(Div, Feature());
        RenderedStyle(js).Should().BeNull("the kernel's scope never styles a silo's features");

        await sut.ApplyProjectLayerScopeAsync(Div, ColorScope("#00ff00", "COELBA.LOCAL"));
        await sut.RenderFeatureAsync(Div, Feature());
        RenderedStyle(js)!.Color.Should().Be("#00ff00");
    }

    [Fact]
    public async Task TheKernelsFeatures_IgnoreASilosScope()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, RepoWithType());

        await sut.ApplyProjectLayerScopeAsync(Div, ColorScope("#00ff00", "coelba.local"));
        await sut.RenderFeatureAsync(Div, Feature());

        RenderedStyle(js).Should().BeNull();
    }

    // ── MapLibre mode ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task MapLibre_ApplyingAScope_SendsItsPayload()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, RepoWithType(), MapRenderMode.MapLibre);
        var scope = ColorScope("#ff0000");

        await sut.ApplyProjectLayerScopeAsync(Div, scope);

        js.Calls.Select(c => c.Identifier).Should().Equal("import", "GeoAssetsMapLibre.applyProjectLayerScope");
        var args = js.Last("GeoAssetsMapLibre.applyProjectLayerScope");
        args[0].Should().Be(Div);
        var payload = args[1].Should().BeOfType<MapLibreLayerScope>().Subject;
        var set = payload.TileSets.Should().ContainSingle().Subject;
        set.TenantDomain.Should().BeEmpty();
        set.Layers.Should().Equal(scope.Overrides);
    }

    [Fact]
    public async Task MapLibre_ANullScope_SendsNull()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, RepoWithType(), MapRenderMode.MapLibre);

        await sut.ApplyProjectLayerScopeAsync(Div, ColorScope("#ff0000"));
        await sut.ApplyProjectLayerScopeAsync(Div, null);

        js.Last("GeoAssetsMapLibre.applyProjectLayerScope").Should().Equal(new object?[] { Div, null });
    }

    [Fact]
    public async Task MapLibre_TheAppliedScope_AlsoStylesTheOverlayFeatures()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, RepoWithType(), MapRenderMode.MapLibre);

        await sut.ApplyProjectLayerScopeAsync(Div, ColorScope("#ff0000"));
        await sut.RenderFeatureAsync(Div, Feature());

        ((LayerStyleOptions?)js.Last("GeoAssetsMapLibre.renderFeature")[3])!.Color.Should().Be("#ff0000");
    }

    [Fact]
    public async Task MapLibre_RuleOverrides_TakeTheirRulesFromTheActiveProvider_ThenThePool_ByTenantDomain()
    {
        var kernelRule = new LayerRule { AssetTypeId = Type.Id, Priority = 1 };
        var siloRule = new LayerRule { AssetTypeId = Type.Id, Priority = 1 };
        var poolKernel = RepoWithType();
        poolKernel.AddLayerRule(kernelRule);
        var siloInner = RepoWithType();
        siloInner.AddLayerRule(siloRule);
        var pool = new ProviderPool();
        pool.Add("silo", SiloProviderProxy.Over(siloInner, "coelba.local"));
        pool.Add("kernel", poolKernel);
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, pool);
        var scope = new ProjectLayerScope
        {
            RuleOverrides =
            [
                new ProjectRuleOverride { TenantDomain = "Coelba.Local", AssetTypeId = Type.Id, RuleId = siloRule.Id, Visible = false },
                new ProjectRuleOverride { TenantDomain = null, AssetTypeId = Type.Id, RuleId = kernelRule.Id, Selectable = false },
            ],
        };

        await sut.ApplyProjectLayerScopeAsync(Div, scope);

        var payload = (MapLibreLayerScope)js.Last("GeoAssetsMapLibre.applyProjectLayerScope")[1]!;
        payload.TileSets.Should().HaveCount(2);
        payload.TileSets[0].TenantDomain.Should().Be("Coelba.Local");
        payload.TileSets[0].Rules.Should().ContainSingle().Which.Should().Match<MapLibreRuleScope>(
            r => r.RuleId == siloRule.Id.ToString() && !r.Visible);
        payload.TileSets[1].TenantDomain.Should().BeEmpty();
        payload.TileSets[1].Rules.Should().ContainSingle().Which.Should().Match<MapLibreRuleScope>(
            r => r.RuleId == kernelRule.Id.ToString() && !r.Selectable);
    }

    [Fact]
    public async Task MapLibre_WithoutAPool_ReadsRulesFromTheActiveProviderOnly()
    {
        var rule = new LayerRule { AssetTypeId = Type.Id, Priority = 1 };
        var repo = RepoWithType();
        repo.AddLayerRule(rule);
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, repo, MapRenderMode.MapLibre);
        var scope = new ProjectLayerScope
        {
            RuleOverrides =
            [
                new ProjectRuleOverride { AssetTypeId = Type.Id, RuleId = rule.Id },
                new ProjectRuleOverride { TenantDomain = "coelba.local", AssetTypeId = Type.Id, RuleId = Guid.NewGuid() },
            ],
        };

        await sut.ApplyProjectLayerScopeAsync(Div, scope);

        var payload = (MapLibreLayerScope)js.Last("GeoAssetsMapLibre.applyProjectLayerScope")[1]!;
        payload.TileSets.Single(s => s.TenantDomain.Length == 0).Rules.Should().ContainSingle();
        payload.TileSets.Single(s => string.Equals(s.TenantDomain, "coelba.local", StringComparison.Ordinal)).Rules.Should().BeEmpty(
            "the kernel provider's rules are never a silo's");
    }

    [Fact]
    public async Task MapLibre_EachTileSet_NamesTheAttributesItsTilesAreAskedFor_LessItsOwnRulesKeys()
    {
        // XD01-512: the same field on the kernel and a silo goes to each set; a key the silo's rules read is never asked of it.
        var siloRule = new LayerRule
        {
            AssetTypeId = Type.Id, Priority = 1, Conditions = [new LayerRuleCondition { Attribute = "material", Value = "wood" }],
        };
        var siloInner = RepoWithType();
        siloInner.AddLayerRule(siloRule);
        var pool = new ProviderPool();
        pool.Add("silo", SiloProviderProxy.Over(siloInner, "coelba.local"));
        pool.Add("kernel", RepoWithType());
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, pool);
        var scope = new ProjectLayerScope
        {
            Labels =
            [
                new ProjectLabelConfig { AssetTypeId = Type.Id, Enabled = true, TextField = "NU_ALTURA" },
                new ProjectLabelConfig { TenantDomain = "COELBA.local", AssetTypeId = Type.Id, Enabled = true, TextField = "material" },
            ],
            Classifications = [new ProjectClassificationScheme { TenantDomain = "coelba.local", AssetTypeId = Type.Id, FieldName = "NU_ALTURA" }],
        };

        await sut.ApplyProjectLayerScopeAsync(Div, scope);

        var payload = (MapLibreLayerScope)js.Last("GeoAssetsMapLibre.applyProjectLayerScope")[1]!;
        payload.TileSets.Single(s => s.TenantDomain.Length == 0).Properties.Should().Equal("NU_ALTURA");
        payload.TileSets.Single(s => string.Equals(s.TenantDomain, "coelba.local", StringComparison.OrdinalIgnoreCase)).Properties.Should().Equal(
            ["NU_ALTURA"], "the silo's rule reads 'material', so its tiles carry it already");
        var json = JsonSerializer.SerializeToElement(payload, JsInteropJson);
        json.GetProperty("tileSets")[0].GetProperty("properties").EnumerateArray().Select(e => e.GetString()).Should().Equal("NU_ALTURA");
    }

    // ── BuildStyleMap ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void BuildStyleMap_ANullScope_IsTheTwoArgumentOverload()
    {
        var repo = RepoWithType();
        var layer = new Layer { Color = "#123456" };
        repo.AddLayer(layer);
        var feature = Feature();
        feature.Properties.LayerId = layer.Id.ToString();

        MapInteropService.BuildStyleMap(repo, [feature], scope: null)
            .Should().BeEquivalentTo(MapInteropService.BuildStyleMap(repo, [feature]));
    }

    [Fact]
    public void BuildStyleMap_AScope_StylesFeaturesNoLayerResolves_AndCarriesHiddenAndInteractive()
    {
        var repo = RepoWithType();
        var scope = TenantLayerScope.For(new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = Type.Id, Visible = false, Selectable = false }],
        }, null);
        var unknown = new GeoFeature { Id = "u", Properties = { AssetTypeId = Guid.NewGuid().ToString() } };

        var map = MapInteropService.BuildStyleMap(repo, [Feature("a"), unknown], scope);

        map.Should().ContainSingle();
        map["a"].Should().Match<LayerStyleOptions>(s => s.Hidden && !s.Interactive && s.Color == "#aa0000");
    }
}
