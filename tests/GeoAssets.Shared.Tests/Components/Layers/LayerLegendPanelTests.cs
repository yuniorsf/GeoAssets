using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Navigation;
using GeoAssets.Core.Services;
using GeoAssets.Provider.WMS;
using GeoAssets.Shared.Components.Layers;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Tests.Services.LayerLegend;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Layers;

/// <summary>
/// XD01-504 — <see cref="LayerLegendPanel"/>: the source → asset type → rule/class hierarchy of the pool, visibility and
/// selectability toggles written as an immutable scope through <see cref="LayerScopeWorkspace"/> (the open Project's, else
/// ephemeral), Alt+↑/↓, drag-and-drop and menu reordering, Solo/Reset, the customized badge, the style hook, "Reset to base"
/// only for a fork owning its scope, and the keyboard/ARIA attributes.
/// </summary>
public sealed class LayerLegendPanelTests : BunitContext
{
    private const string Coelba = "coelba.local";

    private readonly ProviderPool _pool = new();
    private readonly FakeLegendProjectSession _session = new();
    private readonly SidebarPanelState _panelState = new();
    private readonly AssetType _pole = new() { Id = Guid.NewGuid(), Name = "Pole", AllowedGeometryType = GeometryType.Point, Color = "#ff0000" };
    private readonly AssetType _cable = new() { Id = Guid.NewGuid(), Name = "Cable", AllowedGeometryType = GeometryType.LineString, Color = "#00ff00" };
    private readonly AssetType _area = new() { Id = Guid.NewGuid(), Name = "Area", AllowedGeometryType = GeometryType.Polygon, Color = "#0000ff" };
    private readonly AssetType _siloPole = new() { Id = Guid.NewGuid(), Name = "Silo pole", AllowedGeometryType = GeometryType.Point };
    private readonly Layer _wood = new() { Id = Guid.NewGuid(), Name = "Wood", GeometryType = GeometryType.Point, Color = "#8b4513" };
    private readonly Layer _steel = new() { Id = Guid.NewGuid(), Name = "Steel", GeometryType = GeometryType.Point, Color = "#708090" };
    private LayerRule _woodRule = null!;
    private LayerRule _steelRule = null!;

    private sealed class ArgsLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => args.Length == 0 ? key : $"{key}:{string.Join('|', args)}";
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    private LayerScopeWorkspace Workspace => Services.GetRequiredService<LayerScopeWorkspace>();

    private (ProviderEntry Kernel, ProviderEntry Silo) ArrangePool()
    {
        var kernelInner = new TestAssetProvider();
        kernelInner.AddLayer(_wood);
        kernelInner.AddLayer(_steel);
        _woodRule = new LayerRule
        {
            Id = Guid.NewGuid(), AssetTypeId = _pole.Id, LayerId = _wood.Id, Priority = 1,
            Conditions = [new LayerRuleCondition { Attribute = "material", Value = "wood" }],
        };
        _steelRule = new LayerRule { Id = Guid.NewGuid(), AssetTypeId = _pole.Id, LayerId = _steel.Id, Priority = 2 };
        kernelInner.AddLayerRule(_woodRule);
        kernelInner.AddLayerRule(_steelRule);
        var kernel = _pool.Add("Kernel REST", LegendRemoteProviderProxy.Create(kernelInner, null, [_pole, _cable, _area]), "rest");
        var silo = _pool.Add("COELBA", LegendRemoteProviderProxy.Create(new TestAssetProvider(), Coelba, [_siloPole]), "rest");
        return (kernel, silo);
    }

    private IRenderedComponent<LayerLegendPanel> RenderPanel(Action<ComponentParameterCollectionBuilder<LayerLegendPanel>>? parameters = null)
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsLocalizer());
        Services.AddSingleton<IProviderPool>(_pool);
        Services.AddSingleton<IProjectSessionService>(_session);
        Services.AddSingleton<LayerScopeWorkspace>();
        Services.AddSingleton(_panelState);
        return Render<LayerLegendPanel>(parameters ?? (_ => { }));
    }

    private static Project General(ProjectLayerScope? scope = null) =>
        new() { Id = Guid.NewGuid(), Kind = ProjectKind.General, Name = "General", LayerScope = scope };

    private static IElement TypeRow(IRenderedComponent<LayerLegendPanel> panel, string name) =>
        panel.FindAll(".legend-type-row").Single(r => string.Equals(r.QuerySelector(".legend-name")!.TextContent.Trim(), name, StringComparison.Ordinal));

    private static List<string> TypeNames(IRenderedComponent<LayerLegendPanel> panel, int sourceIndex) =>
        [.. panel.FindAll("li.legend-source")[sourceIndex].QuerySelectorAll(".legend-type-row .legend-name").Select(e => e.TextContent.Trim())];

    private static IElement MenuItem(IRenderedComponent<LayerLegendPanel> panel, string key) =>
        panel.FindAll("ul.legend-menu button[role='menuitem']").Single(b => string.Equals(b.TextContent.Trim(), key, StringComparison.Ordinal));

    // ── Hierarchy ────────────────────────────────────────────────────────────

    [Fact]
    public void RendersEverySourceWithItsAssetTypes_InPoolOrder()
    {
        ArrangePool();
        _pool.Add("Basemap", new WmsAssetProvider("https://gw.example/wms", "geoassets:feature"), "wms");

        var panel = RenderPanel();

        panel.Find("ul.legend-tree").GetAttribute("aria-label").Should().Be("map.legend.treeLabel");
        var sources = panel.FindAll("li.legend-source");
        sources.Should().HaveCount(3);
        sources[0].QuerySelector(".legend-source-name")!.TextContent.Should().Be("map.legend.kernel");
        sources[0].QuerySelector(".legend-kind-badge").Should().BeNull();
        sources[1].QuerySelector(".legend-source-name")!.TextContent.Should().Be(Coelba);
        sources[1].QuerySelector(".legend-kind-badge")!.TextContent.Should().Be("map.legend.kind.silo");
        sources[2].QuerySelector(".legend-source-name")!.TextContent.Should().Be("Basemap");
        sources[2].QuerySelector(".legend-kind-badge")!.TextContent.Should().Be("map.legend.kind.wms");
        sources[2].QuerySelector(".legend-note")!.TextContent.Should().Be("map.legend.wmsNoTypes");
        TypeNames(panel, 0).Should().Equal("Pole", "Cable", "Area");
        TypeNames(panel, 1).Should().Equal("Silo pole");
        panel.FindAll(".legend-type-row svg.legend-swatch").Should().HaveCount(4);
    }

    [Fact]
    public void AnEmptyPool_SaysSo()
    {
        var panel = RenderPanel();

        panel.Find(".legend-empty").TextContent.Should().Be("map.legend.empty");
    }

    [Fact]
    public void NoProjectOpen_ShowsTheEphemeralHint_WhoseLinkOpensTheProjectsPanel()
    {
        ArrangePool();
        var panel = RenderPanel();

        panel.Find(".legend-ephemeral-hint button").Click();

        _panelState.OpenPanelId.Should().Be("projects");
    }

    [Fact]
    public void AProjectOpen_ShowsNoEphemeralHint()
    {
        ArrangePool();
        _session.Open(General());

        var panel = RenderPanel();

        panel.FindAll(".legend-ephemeral-hint").Should().BeEmpty();
    }

    [Fact]
    public void ASourceCollapses_AndExpandsAgain()
    {
        ArrangePool();
        var panel = RenderPanel();
        var chevron = panel.Find("li.legend-source .legend-source-row .legend-chevron");
        chevron.GetAttribute("aria-expanded").Should().Be("true");
        chevron.GetAttribute("aria-label").Should().Be("map.legend.collapse:map.legend.kernel");

        chevron.Click();

        panel.Find("li.legend-source .legend-source-row .legend-chevron").GetAttribute("aria-expanded").Should().Be("false");
        TypeNames(panel, 0).Should().BeEmpty();

        panel.Find("li.legend-source .legend-source-row .legend-chevron").Click();

        TypeNames(panel, 0).Should().Equal("Pole", "Cable", "Area");
    }

    [Fact]
    public void ATypeWithRules_ExpandsToItsRulesInPriorityOrder_WithTheirConditions()
    {
        ArrangePool();
        var panel = RenderPanel();
        var chevron = TypeRow(panel, "Pole").QuerySelector(".legend-chevron")!;
        chevron.GetAttribute("aria-expanded").Should().Be("false");
        TypeRow(panel, "Cable").QuerySelector(".legend-chevron").Should().BeNull("a type without rules or classes has no chevron");

        chevron.Click();

        var rules = panel.FindAll(".legend-rule-row");
        rules.Should().HaveCount(2);
        rules[0].QuerySelector(".legend-sub")!.TextContent.Should().Be("material = wood");
        rules[0].QuerySelector(".legend-name")!.TextContent.Should().Contain("Wood");
        rules[1].QuerySelector(".legend-sub")!.TextContent.Should().Be("map.legend.ruleAll");
    }

    // ── Source checkbox ──────────────────────────────────────────────────────

    [Fact]
    public void TheSourceCheckbox_DisablesAndEnablesThePoolEntry()
    {
        var (_, silo) = ArrangePool();
        var panel = RenderPanel();
        var checkbox = panel.FindAll(".legend-source-row input.legend-check")[1];
        checkbox.GetAttribute("aria-label").Should().Be($"map.legend.toggleVisible:{Coelba}");

        checkbox.Change(false);

        silo.IsEnabled.Should().BeFalse();
        _session.LayerScopeWrites.Should().BeEmpty("a source is the pool's, not the scope's");

        panel.FindAll(".legend-source-row input.legend-check")[1].Change(true);

        silo.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public void TwoKernelEntries_AreOneSource_WhoseCheckboxTogglesBoth()
    {
        var (kernel, silo) = ArrangePool();
        var cableLayer = new Layer { Id = Guid.NewGuid(), Name = "Cable line", GeometryType = GeometryType.LineString };
        var secondInner = new TestAssetProvider();
        secondInner.AddLayer(cableLayer);
        var second = _pool.Add("Kernel REST (2)", LegendRemoteProviderProxy.Create(secondInner, null, [_cable]), "rest");
        _pool.Disable(kernel.Id);

        var panel = RenderPanel();

        panel.FindAll("li.legend-source").Should().HaveCount(2, "the kernel's entries are one source (XD01-506)");
        TypeNames(panel, 0).Should().Equal("Pole", "Cable", "Area");
        var checkbox = panel.FindAll(".legend-source-row input.legend-check")[0];
        checkbox.HasAttribute("checked").Should().BeTrue("one merged entry is enabled");

        checkbox.Change(false);

        kernel.IsEnabled.Should().BeFalse();
        second.IsEnabled.Should().BeFalse();
        silo.IsEnabled.Should().BeTrue();
        panel.FindAll(".legend-source-row input.legend-check")[0].HasAttribute("checked").Should().BeFalse();

        panel.FindAll(".legend-source-row input.legend-check")[0].Change(true);

        kernel.IsEnabled.Should().BeTrue();
        second.IsEnabled.Should().BeTrue();
        _session.LayerScopeWrites.Should().BeEmpty();
    }

    // ── Visibility / selectability ───────────────────────────────────────────

    [Fact]
    public void HidingAType_WithNoProject_KeepsAnEphemeralScope()
    {
        ArrangePool();
        var panel = RenderPanel();

        TypeRow(panel, "Cable").QuerySelector("input.legend-check")!.Change(false);

        _session.LayerScopeWrites.Should().BeEmpty();
        var created = Workspace.Ephemeral!.Overrides.Should().ContainSingle().Subject;
        created.LayerId.Should().Be(_cable.Id);
        created.TenantDomain.Should().BeNull();
        created.Visible.Should().BeFalse();
        created.Selectable.Should().BeTrue();
        TypeRow(panel, "Cable").ClassList.Should().Contain("legend-hidden");
        TypeRow(panel, "Cable").QuerySelector(".legend-override-badge")!.TextContent.Should().Be("map.legend.customized");
    }

    [Fact]
    public void HidingASilosType_WithAProjectOpen_SetsTheProjectsScope_ForThatSiloOnly()
    {
        ArrangePool();
        var kernelOverride = new ProjectLayerOverride { LayerId = _siloPole.Id, Visible = true, Selectable = true, SortOrder = 9 };
        var project = General(new ProjectLayerScope { Overrides = [kernelOverride] });
        var original = project.LayerScope;
        _session.Open(project);
        var panel = RenderPanel();

        TypeRow(panel, "Silo pole").QuerySelector("input.legend-check")!.Change(false);

        var written = _session.LayerScopeWrites.Should().ContainSingle().Subject;
        written.Should().NotBeSameAs(original);
        original!.Overrides.Should().ContainSingle("the open scope is never edited in place");
        written.Overrides.Should().HaveCount(2);
        written.Overrides.Should().ContainSingle(o => string.Equals(o.TenantDomain, Coelba, StringComparison.Ordinal) && o.LayerId == _siloPole.Id && !o.Visible);
        written.Overrides.Single(o => o.TenantDomain is null).Should().BeEquivalentTo(kernelOverride);
        Workspace.Ephemeral.Should().BeNull();
    }

    [Fact]
    public void TheSelectableToggle_IsAPressedButton_ThatWritesSelectability()
    {
        ArrangePool();
        _session.Open(General());
        var panel = RenderPanel();
        var toggle = TypeRow(panel, "Pole").QuerySelector(".legend-select-toggle")!;
        toggle.GetAttribute("aria-pressed").Should().Be("true");
        toggle.GetAttribute("aria-label").Should().Be("map.legend.selectable:Pole");

        toggle.Click();

        _session.LayerScopeWrites.Should().ContainSingle().Which.Overrides.Should()
            .ContainSingle(o => o.LayerId == _pole.Id && !o.Selectable && o.Visible);
        var after = TypeRow(panel, "Pole").QuerySelector(".legend-select-toggle")!;
        after.GetAttribute("aria-pressed").Should().Be("false");
        after.ClassList.Should().Contain("legend-select-off");
    }

    [Fact]
    public void HidingARule_WritesARuleOverride()
    {
        ArrangePool();
        _session.Open(General());
        var panel = RenderPanel();
        TypeRow(panel, "Pole").QuerySelector(".legend-chevron")!.Click();

        panel.FindAll(".legend-rule-row")[0].QuerySelector("input.legend-check")!.Change(false);

        _session.LayerScopeWrites.Should().ContainSingle().Which.RuleOverrides.Should()
            .ContainSingle(r => r.RuleId == _woodRule.Id && r.AssetTypeId == _pole.Id && !r.Visible && r.TenantDomain == null);
        panel.FindAll(".legend-rule-row")[0].ClassList.Should().Contain("legend-hidden");
        TypeRow(panel, "Pole").QuerySelector(".legend-override-badge").Should().NotBeNull("a customized rule customizes its type");
    }

    [Fact]
    public void AClassifiedType_ListsItsClasses_AndAClassToggleWritesIt()
    {
        ArrangePool();
        var scope = new ProjectLayerScope
        {
            Classifications =
            [
                new ProjectClassificationScheme
                {
                    AssetTypeId = _cable.Id, FieldName = "voltage",
                    Classes =
                    [
                        new ProjectClassificationClass { Label = "LV", Color = "#111111", Count = 4 },
                        new ProjectClassificationClass { Label = "MV", Color = "#222222" },
                    ],
                },
            ],
        };
        _session.Open(General(scope));
        var panel = RenderPanel();
        TypeRow(panel, "Cable").QuerySelector(".legend-chevron")!.Click();

        panel.Find(".legend-classification-title").TextContent.Should().Be("map.legend.classification:voltage");
        var classes = panel.FindAll(".legend-class-row");
        classes.Should().HaveCount(2);
        classes[0].QuerySelector(".legend-count")!.TextContent.Should().Be("4");

        classes[1].QuerySelector(".legend-select-toggle")!.Click();

        _session.LayerScopeWrites.Should().ContainSingle().Which.Classifications[0].Classes[1].Selectable.Should().BeFalse();
        scope.Classifications[0].Classes[1].Selectable.Should().BeTrue("the edit is immutable");
    }

    // ── Reordering ───────────────────────────────────────────────────────────

    [Fact]
    public void AltArrowDown_OnAHandle_MovesTheTypeDown_AndAnnouncesIt()
    {
        ArrangePool();
        _session.Open(General());
        var panel = RenderPanel();
        var handle = TypeRow(panel, "Pole").QuerySelector(".legend-handle")!;
        handle.GetAttribute("aria-label").Should().Be("map.legend.reorder:Pole");

        handle.KeyDown(new KeyboardEventArgs { Key = "ArrowDown", AltKey = true });

        TypeNames(panel, 0).Should().Equal("Cable", "Pole", "Area");
        var written = _session.LayerScopeWrites.Should().ContainSingle().Subject;
        written.Overrides.Select(o => (o.LayerId, o.SortOrder)).Should().BeEquivalentTo([(_cable.Id, 3), (_pole.Id, 2), (_area.Id, 1)]);
        panel.Find("[aria-live='polite']").TextContent.Should().Be("map.legend.moved:Pole|2|3");
    }

    [Fact]
    public void AltArrowUp_OnTheTopmost_StaysPut_AndAPlainArrowDoesNothing()
    {
        ArrangePool();
        var panel = RenderPanel();

        TypeRow(panel, "Pole").QuerySelector(".legend-handle")!.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        Workspace.Ephemeral.Should().BeNull("a plain arrow key doesn't reorder");

        TypeRow(panel, "Pole").QuerySelector(".legend-handle")!.KeyDown(new KeyboardEventArgs { Key = "ArrowUp", AltKey = true });

        TypeNames(panel, 0).Should().Equal("Pole", "Cable", "Area");
        panel.Find("[aria-live='polite']").TextContent.Should().Be("map.legend.moved:Pole|1|3");
    }

    [Fact]
    public void AltArrowUp_OnASecondRule_MakesItEvaluatedFirst()
    {
        ArrangePool();
        _session.Open(General());
        var panel = RenderPanel();
        TypeRow(panel, "Pole").QuerySelector(".legend-chevron")!.Click();

        panel.FindAll(".legend-rule-row")[1].QuerySelector(".legend-handle")!.KeyDown(new KeyboardEventArgs { Key = "ArrowUp", AltKey = true });

        var rules = _session.LayerScopeWrites.Should().ContainSingle().Subject.RuleOverrides;
        rules.Single(r => r.RuleId == _steelRule.Id).PriorityOverride.Should().Be(0);
        rules.Single(r => r.RuleId == _woodRule.Id).PriorityOverride.Should().Be(1);
        panel.FindAll(".legend-rule-row")[0].QuerySelector(".legend-sub")!.TextContent.Should().Be("map.legend.ruleAll");
        panel.Find("[aria-live='polite']").TextContent.Should().Be("map.legend.moved:Steel|1|2");
    }

    [Fact]
    public void DraggingATypeOntoTheTopRow_MovesItToTheTop()
    {
        ArrangePool();
        var panel = RenderPanel();

        TypeRow(panel, "Area").DragStart();
        TypeRow(panel, "Pole").DragEnter();
        TypeRow(panel, "Pole").ClassList.Should().Contain("legend-drop-before");
        TypeRow(panel, "Pole").Drop();

        TypeNames(panel, 0).Should().Equal("Area", "Pole", "Cable");
        panel.FindAll(".legend-drop-before, .legend-drop-after").Should().BeEmpty();
    }

    [Fact]
    public void DroppingATypeOfAnotherSource_ChangesNothing()
    {
        ArrangePool();
        var panel = RenderPanel();

        TypeRow(panel, "Silo pole").DragStart();
        TypeRow(panel, "Pole").DragEnter();
        TypeRow(panel, "Pole").Drop();

        Workspace.Ephemeral.Should().BeNull();
        TypeNames(panel, 0).Should().Equal("Pole", "Cable", "Area");
    }

    [Fact]
    public void TheMenu_MovesUpAndDown_DisabledAtTheEnds()
    {
        ArrangePool();
        var panel = RenderPanel();

        TypeRow(panel, "Pole").QuerySelector(".legend-menu-button")!.Click();
        MenuItem(panel, "map.legend.moveUp").HasAttribute("disabled").Should().BeTrue();
        MenuItem(panel, "map.legend.moveDown").HasAttribute("disabled").Should().BeFalse();
        MenuItem(panel, "map.legend.moveDown").Click();

        TypeNames(panel, 0).Should().Equal("Cable", "Pole", "Area");
        panel.FindAll("ul.legend-menu").Should().BeEmpty("an action closes the menu");

        TypeRow(panel, "Area").QuerySelector(".legend-menu-button")!.Click();
        MenuItem(panel, "map.legend.moveDown").HasAttribute("disabled").Should().BeTrue();
    }

    // ── Menu: ARIA, Solo, Reset, hooks ───────────────────────────────────────

    [Fact]
    public void TheMenu_IsAnAriaMenu_ClosedByEscapeOrTheBackdrop()
    {
        ArrangePool();
        var panel = RenderPanel();
        var button = TypeRow(panel, "Pole").QuerySelector(".legend-menu-button")!;
        button.GetAttribute("aria-haspopup").Should().Be("menu");
        button.GetAttribute("aria-expanded").Should().Be("false");
        button.GetAttribute("aria-label").Should().Be("map.legend.menu:Pole");

        button.Click();

        TypeRow(panel, "Pole").QuerySelector(".legend-menu-button")!.GetAttribute("aria-expanded").Should().Be("true");
        panel.Find("ul.legend-menu").GetAttribute("role").Should().Be("menu");
        panel.FindAll("ul.legend-menu button").Should().OnlyContain(b => string.Equals(b.GetAttribute("role"), "menuitem", StringComparison.Ordinal));

        panel.Find("ul.legend-menu").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        panel.FindAll("ul.legend-menu").Should().BeEmpty();

        TypeRow(panel, "Pole").QuerySelector(".legend-menu-button")!.Click();
        panel.Find(".legend-menu-backdrop").Click();

        panel.FindAll("ul.legend-menu").Should().BeEmpty();
    }

    [Fact]
    public void Solo_HidesEveryOtherTypeOfEverySource_ThenUnsoloShowsThemAgain()
    {
        ArrangePool();
        var panel = RenderPanel();

        TypeRow(panel, "Cable").QuerySelector(".legend-menu-button")!.Click();
        MenuItem(panel, "map.legend.solo").Click();

        panel.FindAll(".legend-type-row.legend-hidden").Select(r => r.QuerySelector(".legend-name")!.TextContent.Trim())
            .Should().BeEquivalentTo("Pole", "Area", "Silo pole");
        Workspace.Ephemeral!.Overrides.Should().Contain(o => string.Equals(o.TenantDomain, Coelba, StringComparison.Ordinal) && o.LayerId == _siloPole.Id && !o.Visible);

        TypeRow(panel, "Cable").QuerySelector(".legend-menu-button")!.Click();
        MenuItem(panel, "map.legend.unsolo").Click();

        panel.FindAll(".legend-type-row.legend-hidden").Should().BeEmpty();
    }

    [Fact]
    public void Reset_IsDisabledUntilCustomized_ThenDropsTheCustomization()
    {
        ArrangePool();
        var scope = new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride
                {
                    LayerId = _cable.Id, Visible = true, Selectable = true, SortOrder = 0,
                    Style = new ProjectStyleOverride { Color = "#abcdef" },
                },
            ],
        };
        _session.Open(General(scope));
        var panel = RenderPanel();
        TypeRow(panel, "Pole").QuerySelector(".legend-override-badge").Should().BeNull();
        TypeRow(panel, "Pole").QuerySelector(".legend-menu-button")!.Click();
        MenuItem(panel, "map.legend.reset").HasAttribute("disabled").Should().BeTrue();
        panel.Find(".legend-menu-backdrop").Click();

        TypeRow(panel, "Cable").QuerySelector(".legend-override-badge")!.GetAttribute("title").Should().Be("map.legend.customizedHint");
        TypeRow(panel, "Cable").QuerySelector(".legend-swatch path")!.GetAttribute("stroke").Should().Be("#abcdef");
        TypeRow(panel, "Cable").QuerySelector(".legend-menu-button")!.Click();
        MenuItem(panel, "map.legend.reset").Click();

        _session.LayerScopeWrites.Should().ContainSingle().Which.Overrides.Should().BeEmpty();
        TypeRow(panel, "Cable").QuerySelector(".legend-override-badge").Should().BeNull();
        TypeRow(panel, "Cable").QuerySelector(".legend-swatch path")!.GetAttribute("stroke").Should().Be("#00ff00");
    }

    [Fact]
    public void AnOrderOnlyOverride_ShowsNoBadge()
    {
        ArrangePool();
        _session.Open(General(new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = _area.Id, Visible = true, Selectable = true, SortOrder = 5 }],
        }));

        var panel = RenderPanel();

        TypeNames(panel, 0).Should().Equal("Area", "Pole", "Cable");
        panel.FindAll(".legend-override-badge").Should().BeEmpty();
    }

    [Fact]
    public void ASwatchClick_RaisesOnConfigureStyle_WithTheRowsKey()
    {
        ArrangePool();
        var keys = new List<LayerLegendItemKey>();
        var panel = RenderPanel(p => p.Add(x => x.OnConfigureStyle, (LayerLegendItemKey k) => keys.Add(k)));

        var swatch = TypeRow(panel, "Silo pole").QuerySelector(".legend-swatch-button")!;
        swatch.GetAttribute("aria-label").Should().Be("map.legend.configureStyleOf:Silo pole");
        swatch.Click();
        TypeRow(panel, "Pole").QuerySelector(".legend-chevron")!.Click();
        panel.FindAll(".legend-rule-row")[0].QuerySelector(".legend-swatch-button")!.Click();

        keys.Should().Equal(new LayerLegendItemKey(Coelba, _siloPole.Id), new LayerLegendItemKey(null, _pole.Id, _woodRule.Id));
    }

    [Fact]
    public void TheMenusConfigureStyle_RaisesOnConfigureStyle_AndClosesTheMenu()
    {
        ArrangePool();
        LayerLegendItemKey? raised = null;
        var panel = RenderPanel(p => p.Add(x => x.OnConfigureStyle, (LayerLegendItemKey k) => raised = k));

        TypeRow(panel, "Area").QuerySelector(".legend-menu-button")!.Click();
        MenuItem(panel, "map.legend.configureStyle").Click();

        raised.Should().Be(new LayerLegendItemKey(null, _area.Id));
        panel.FindAll("ul.legend-menu").Should().BeEmpty();
    }

    [Fact]
    public void Classify_IsDisabledWithoutAHandler()
    {
        ArrangePool();
        var panel = RenderPanel();

        TypeRow(panel, "Pole").QuerySelector(".legend-menu-button")!.Click();

        MenuItem(panel, "map.legend.classify").HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void Classify_WithAHandler_RaisesOnClassify()
    {
        ArrangePool();
        LayerLegendItemKey? raised = null;
        var panel = RenderPanel(p => p.Add(x => x.OnClassify, (LayerLegendItemKey k) => raised = k));

        TypeRow(panel, "Silo pole").QuerySelector(".legend-menu-button")!.Click();
        MenuItem(panel, "map.legend.classify").Click();

        raised.Should().Be(new LayerLegendItemKey(Coelba, _siloPole.Id));
    }

    // ── Reset to base / external changes ─────────────────────────────────────

    [Fact]
    public void ResetToBase_ShownOnlyForAForkOwningItsScope_AndResetsIt()
    {
        ArrangePool();
        var owned = new ProjectLayerScope();
        _session.Open(
            new Project { Kind = ProjectKind.User, ParentProjectId = Guid.NewGuid(), LayerScope = owned },
            new Project { Kind = ProjectKind.User, ParentProjectId = Guid.NewGuid(), LayerScope = owned });
        var panel = RenderPanel();

        panel.Find(".legend-header-actions button").Click();

        _session.ResetLayerScopeCalls.Should().Be(1);
        panel.WaitForAssertion(() => panel.FindAll(".legend-header-actions").Should().BeEmpty());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResetToBase_HiddenWithoutAProjectOrForAGeneralOne(bool generalOpen)
    {
        ArrangePool();
        if (generalOpen) _session.Open(General(new ProjectLayerScope()));

        var panel = RenderPanel();

        panel.FindAll(".legend-header-actions").Should().BeEmpty();
    }

    [Fact]
    public void OpeningAProject_ReRendersWithItsScope_AndDropsTheEphemeralOne()
    {
        ArrangePool();
        var panel = RenderPanel();
        TypeRow(panel, "Pole").QuerySelector("input.legend-check")!.Change(false);
        TypeRow(panel, "Pole").ClassList.Should().Contain("legend-hidden");

        _session.Open(General(new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = _area.Id, Visible = false, Selectable = true }],
        }));

        panel.WaitForAssertion(() =>
        {
            TypeRow(panel, "Pole").ClassList.Should().NotContain("legend-hidden");
            TypeRow(panel, "Area").ClassList.Should().Contain("legend-hidden");
            panel.FindAll(".legend-ephemeral-hint").Should().BeEmpty();
        });
        Workspace.Ephemeral.Should().BeNull();
    }

    [Fact]
    public void Dispose_UnsubscribesFromTheSession()
    {
        ArrangePool();
        var panel = RenderPanel();

        panel.Instance.Dispose();
        Workspace.Dispose();

        _session.HasSubscribers.Should().BeFalse();
    }

    [Fact]
    public void TheVisibilityCheckboxes_AreLabelled()
    {
        ArrangePool();
        var panel = RenderPanel();

        TypeRow(panel, "Pole").QuerySelector("input.legend-check")!.GetAttribute("aria-label").Should().Be("map.legend.toggleVisible:Pole");
        TypeRow(panel, "Pole").GetAttribute("draggable").Should().Be("true");
    }
}
