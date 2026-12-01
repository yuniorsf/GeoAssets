using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Components.Layers;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Tests.Services.LayerLegend;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static GeoAssets.Shared.Tests.Services.CustomShapeFixtures;

namespace GeoAssets.Shared.Tests.Components.Layers;

/// <summary>
/// XD01-511 — the Project shape controls: <see cref="MarkerShapePicker"/>'s "Project shapes" group (one labelled radio per
/// shape, the set or inherited one checked, picking one raised, ＋ creating one into the library and picking it),
/// <see cref="MarkerShapeEditorDialog"/> (a template fills the path, an invalid one shows its message and disables Save, a
/// pasted SVG's script never reaches the page — only its path data —, previews at three sizes on two themes, Escape,
/// Cancel and the backdrop cancel, the library cap) and <see cref="MarkerShapeLibraryPanel"/> (empty, edit, delete — asking
/// first when in use, its uses then circles).
/// </summary>
public sealed class MarkerShapeComponentsTests : BunitContext
{
    private readonly FakeLegendProjectSession _session = new();

    private sealed class ArgsLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => args.Length == 0 ? key : $"{key}:{string.Join('|', args)}";
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    public MarkerShapeComponentsTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsLocalizer());
    }

    private LayerScopeWorkspace UseWorkspace()
    {
        Services.AddSingleton<IProjectSessionService>(_session);
        Services.AddSingleton<LayerScopeWorkspace>();
        return Services.GetRequiredService<LayerScopeWorkspace>();
    }

    private static string Option(Guid id) => $"#t-shape-custom-{id:N}";

    // ── MarkerShapePicker: the Project shapes ───────────────────────────────────────────────────────────────

    private IRenderedComponent<MarkerShapePicker> RenderPicker(
        IReadOnlyList<ProjectMarkerSymbol>? shapes,
        MarkerShape? value = null,
        Guid? symbolId = null,
        MarkerShape inherited = MarkerShape.Circle,
        Guid? inheritedSymbolId = null,
        Action<Guid>? picked = null,
        Action<MarkerShape?>? changed = null) =>
        Render<MarkerShapePicker>(p => p
            .Add(c => c.IdPrefix, "t")
            .Add(c => c.Value, value)
            .Add(c => c.SymbolId, symbolId)
            .Add(c => c.Inherited, inherited)
            .Add(c => c.InheritedSymbolId, inheritedSymbolId)
            .Add(c => c.AllowInherit, true)
            .Add(c => c.ProjectShapes, shapes)
            .Add(c => c.SymbolPicked, picked ?? (_ => { }))
            .Add(c => c.ValueChanged, changed ?? (_ => { })));

    [Fact]
    public void Picker_WithoutProjectShapes_HasNoProjectGroup()
    {
        var picker = RenderPicker(null);

        picker.FindAll("#t-project-shapes").Should().BeEmpty();
        picker.FindAll("[role='radio']").Should().HaveCount(MarkerShapes.All.Count);
    }

    [Fact]
    public void Picker_ProjectShapes_AreASecondRadioGroup_OneLabelledRadioPerShape_DrawnFromTheirOutline()
    {
        var picker = RenderPicker([Recloser(), Pin()]);

        var group = picker.Find("#t-project-shapes");
        group.GetAttribute("role").Should().Be("radiogroup");
        group.GetAttribute("aria-label").Should().Be("layerStyle.markerShape.projectShapes");
        var options = group.QuerySelectorAll("[role='radio']");
        options.Select(o => o.Id).Should().Equal($"t-shape-custom-{RecloserId:N}", $"t-shape-custom-{PinId:N}");
        picker.Find(Option(RecloserId)).GetAttribute("aria-label").Should().Be("Recloser");
        picker.Find(Option(RecloserId)).GetAttribute("title").Should().Be("Recloser");
        var path = picker.Find($"{Option(RecloserId)} svg path");
        path.GetAttribute("fill-rule").Should().Be("evenodd");
        path.GetAttribute("d").Should().Be(SvgPathOutline.Scaled(Recloser().Outline, 8, 8, 6.5));
    }

    [Fact]
    public void Picker_AnEmptyLibrary_ShowsTheGroupForItsPlusButtonOnly()
    {
        UseWorkspace();

        var picker = RenderPicker([]);

        picker.Find("#t-project-shapes").QuerySelectorAll("[role='radio']").Should().BeEmpty();
        picker.FindAll("#t-shape-new").Should().ContainSingle();
    }

    [Fact]
    public void Picker_TheSetProjectShape_IsTheOnlyOneChecked()
    {
        var picker = RenderPicker([Recloser(), Pin()], MarkerShape.Custom, PinId);

        picker.FindAll("[role='radio'][aria-checked='true']").Select(r => r.Id).Should().Equal($"t-shape-custom-{PinId:N}");
        picker.Find(Option(PinId)).ClassList.Should().Contain("btn-primary");
    }

    [Fact]
    public void Picker_TheInheritedProjectShape_IsChecked_WhileNoneIsSet()
    {
        var picker = RenderPicker([Recloser(), Pin()], inherited: MarkerShape.Custom, inheritedSymbolId: RecloserId);

        picker.FindAll("[role='radio'][aria-checked='true']").Select(r => r.Id).Should().Equal($"t-shape-custom-{RecloserId:N}");
    }

    [Fact]
    public void Picker_ACustomValueNamingAMissingShape_ChecksNothing() =>
        RenderPicker([Pin()], MarkerShape.Custom, RecloserId).FindAll("[role='radio'][aria-checked='true']").Should().BeEmpty();

    [Fact]
    public void Picker_ClickingAProjectShape_RaisesSymbolPicked_NotValueChanged()
    {
        var picked = new List<Guid>();
        var changed = new List<MarkerShape?>();
        var picker = RenderPicker([Recloser(), Pin()], picked: picked.Add, changed: changed.Add);

        picker.Find(Option(PinId)).Click();

        picked.Should().Equal(PinId);
        changed.Should().BeEmpty();
    }

    [Fact]
    public void Picker_ABuiltInShape_StillRaisesValueChanged()
    {
        var changed = new List<MarkerShape?>();
        var picker = RenderPicker([Recloser()], MarkerShape.Custom, RecloserId, changed: changed.Add);

        picker.Find("#t-shape-star").Click();

        changed.Should().Equal(MarkerShape.Star);
    }

    [Fact]
    public void Picker_WithoutAWorkspace_OffersNoPlus()
    {
        RenderPicker([Recloser()]).FindAll("#t-shape-new").Should().BeEmpty();
    }

    [Fact]
    public void Picker_Plus_CreatesTheShapeInTheLibrary_AndPicksIt()
    {
        var workspace = UseWorkspace();
        var picked = new List<Guid>();
        var picker = RenderPicker([Recloser()], picked: picked.Add);

        picker.Find("#t-shape-new").Click();
        picker.Find("#t-shape-editor-name").Change("Switch");
        picker.Find("#t-shape-editor-path").Input("M 0 0 L 10 0 L 5 10 Z");
        picker.Find("#t-shape-editor-save").Click();

        var created = workspace.Current!.MarkerSymbols.Should().ContainSingle().Subject;
        created.Name.Should().Be("Switch");
        created.Outline.Should().Be("M -1 -1 L 1 -1 L 0 1 Z");
        picked.Should().Equal(created.Id);
        picker.FindAll("#t-shape-editor-title").Should().BeEmpty("the editor closed");
    }

    [Fact]
    public void Picker_Plus_Cancelled_ChangesNothing()
    {
        var workspace = UseWorkspace();
        var picked = new List<Guid>();
        var picker = RenderPicker([Recloser()], picked: picked.Add);

        picker.Find("#t-shape-new").Click();
        picker.Find("#t-shape-editor-cancel").Click();

        workspace.Current.Should().BeNull();
        picked.Should().BeEmpty();
        picker.FindAll("#t-shape-editor-title").Should().BeEmpty();
    }

    [Fact]
    public void Picker_Plus_IsDisabledAtTheCap()
    {
        UseWorkspace();
        var full = Enumerable.Range(0, ProjectMarkerSymbol.MaxPerProject).Select(_ => Symbol(Guid.NewGuid())).ToList();

        RenderPicker(full).Find("#t-shape-new").HasAttribute("disabled").Should().BeTrue();
        RenderPicker(full.Take(199).ToList()).Find("#t-shape-new").HasAttribute("disabled").Should().BeFalse();
    }

    // ── MarkerShapeEditorDialog ─────────────────────────────────────────────────────────────────────────────

    private IRenderedComponent<MarkerShapeEditorDialog> RenderEditor(
        ProjectMarkerSymbol? symbol = null, int libraryCount = 0, List<ProjectMarkerSymbol>? saved = null, Action? cancelled = null) =>
        Render<MarkerShapeEditorDialog>(p => p
            .Add(c => c.IdPrefix, "e")
            .Add(c => c.Symbol, symbol)
            .Add(c => c.LibraryCount, libraryCount)
            .Add(c => c.OnSave, s => saved?.Add(s))
            .Add(c => c.OnCancel, () => cancelled?.Invoke()));

    private static bool SaveDisabled(IRenderedComponent<MarkerShapeEditorDialog> editor) => editor.Find("#e-save").HasAttribute("disabled");

    [Fact]
    public void Editor_IsAModalDialog_LabelledByItsTitle_EmptyAtFirst_SaveDisabled()
    {
        var editor = RenderEditor();

        var dialog = editor.Find(".marker-shape-editor");
        dialog.GetAttribute("role").Should().Be("dialog");
        dialog.GetAttribute("aria-modal").Should().Be("true");
        dialog.GetAttribute("aria-labelledby").Should().Be("e-title");
        editor.Find("#e-title").TextContent.Should().Be("layerStyle.shapes.editor.titleNew");
        editor.Find("#e-status").TextContent.Trim().Should().Be("layerStyle.shapes.error.empty");
        editor.Find("#e-status").GetAttribute("role").Should().Be("status");
        SaveDisabled(editor).Should().BeTrue();
        editor.Find("#e-name").GetAttribute("maxlength").Should().Be("80");
    }

    [Fact]
    public void Editor_AValidPathAndAName_EnableSave_WhichRaisesTheNewShape()
    {
        var saved = new List<ProjectMarkerSymbol>();
        var editor = RenderEditor(saved: saved);

        editor.Find("#e-path").Input("M 0 0 H 10 V 10 H 0 Z M 3 3 H 7 V 7 H 3 Z");
        editor.Find("#e-status").TextContent.Trim().Should().Be("layerStyle.shapes.editor.valid:2|8");
        SaveDisabled(editor).Should().BeTrue("no name yet");
        editor.Find("#e-name").Change("  Recloser  ");
        SaveDisabled(editor).Should().BeFalse();
        editor.Find("#e-save").Click();

        var symbol = saved.Should().ContainSingle().Subject;
        symbol.Id.Should().NotBe(Guid.Empty);
        symbol.Name.Should().Be("Recloser");
        symbol.Outline.Should().Be(SvgPathOutline.Parse("M 0 0 H 10 V 10 H 0 Z M 3 3 H 7 V 7 H 3 Z").Outline);
        symbol.Version.Should().Be(SvgPathOutline.VersionOf(symbol.Outline));
        symbol.Anchor.Should().BeNull();
    }

    [Fact]
    public void Editor_AnInvalidPath_ShowsItsMessage_MarksTheFieldInvalid_AndDisablesSave()
    {
        var saved = new List<ProjectMarkerSymbol>();
        var editor = RenderEditor(saved: saved);
        editor.Find("#e-name").Change("x");

        editor.Find("#e-path").Input("M 0 0 L 10 x");

        editor.Find("#e-status").TextContent.Trim().Should().Be("layerStyle.shapes.error.syntax:12");
        editor.Find("#e-status").ClassList.Should().Contain("marker-shape-editor-error");
        editor.Find("#e-path").GetAttribute("aria-invalid").Should().Be("true");
        SaveDisabled(editor).Should().BeTrue();
        editor.Find("#e-save").Click();
        saved.Should().BeEmpty();
        editor.FindAll(".marker-shape-editor-preview svg path").Should().BeEmpty("nothing to preview");
    }

    [Theory]
    [InlineData("M 0 0 Z", "layerStyle.shapes.error.degenerate")]
    [InlineData("M 0 0 h2v2h-2z M 3 0 h2v2h-2z M 6 0 h2v2h-2z M 9 0 h2v2h-2z M 12 0 h2v2h-2z M 15 0 h2v2h-2z M 18 0 h2v2h-2z M 21 0 h2v2h-2z M 24 0 h2v2h-2z", "layerStyle.shapes.error.tooManyRings:8")]
    public void Editor_EachRefusal_HasItsMessage(string path, string message)
    {
        var editor = RenderEditor();

        editor.Find("#e-path").Input(path);

        editor.Find("#e-status").TextContent.Trim().Should().Be(message);
    }

    [Fact]
    public void Editor_ATemplate_FillsThePathTheNameAndTheAnchor()
    {
        var saved = new List<ProjectMarkerSymbol>();
        var editor = RenderEditor(saved: saved);

        editor.Find("#e-template").Change("pin");

        editor.Find("#e-path").GetAttribute("value").Should().Be(MarkerShapeTemplatesPath("pin"));
        editor.Find("#e-name").GetAttribute("value").Should().Be("layerStyle.shapes.template.pin");
        editor.Find("#e-anchor option[value='bottom']").HasAttribute("selected").Should().BeTrue();
        editor.Find("#e-save").Click();
        saved.Should().ContainSingle().Which.Anchor.Should().Be(MarkerSymbolAnchor.Bottom);
    }

    [Fact]
    public void Editor_ATemplate_KeepsANameAlreadyTyped()
    {
        var editor = RenderEditor();
        editor.Find("#e-name").Change("Mine");

        editor.Find("#e-template").Change("recloser");

        editor.Find("#e-name").GetAttribute("value").Should().Be("Mine");
        editor.Find("#e-status").TextContent.Trim().Should().StartWith("layerStyle.shapes.editor.valid:2|");
    }

    [Fact]
    public void Editor_ListsEveryTemplate()
    {
        var editor = RenderEditor();

        var expected = new List<string?> { string.Empty };
        expected.AddRange(GeoAssets.Shared.Services.MarkerShapeTemplates.All.Select(t => t.Key));

        editor.FindAll("#e-template option").Select(o => o.GetAttribute("value")).Should().Equal(expected);
    }

    private static string MarkerShapeTemplatesPath(string key) =>
        GeoAssets.Shared.Services.MarkerShapeTemplates.All.Single(t => string.Equals(t.Key, key, StringComparison.Ordinal)).PathData;

    [Fact]
    public void Editor_APastedSvgWithAScript_KeepsOnlyItsPathData_NothingOfItReachesThePage()
    {
        var editor = RenderEditor();
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" onload="alert('svg')">
              <script>alert('xss')</script>
              <path d="M0 0 H10 V10 H0 Z" onclick="alert('path')"/>
            </svg>
            """;

        editor.Find("#e-svg").Change(svg);

        editor.Find("#e-path").GetAttribute("value").Should().Be("M0 0 H10 V10 H0 Z");
        editor.Find("#e-status").TextContent.Trim().Should().Be("layerStyle.shapes.editor.valid:1|4");
        editor.FindAll("script").Should().BeEmpty();
        editor.FindAll("[onload], [onclick]").Should().BeEmpty();
        var previews = editor.FindAll(".marker-shape-editor-preview svg path");
        previews.Should().HaveCount(6);
        foreach (var preview in previews) preview.GetAttribute("d").Should().MatchRegex(@"^[MLZ0-9 .\-]+$");
        editor.Find("#e-svg").GetAttribute("value").Should().Contain("<script>", "the pasted text stays only as the textarea's value");
    }

    [Theory]
    [InlineData("not xml", "layerStyle.shapes.error.notSvg")]
    [InlineData("<svg><rect/></svg>", "layerStyle.shapes.error.noPath")]
    public void Editor_ARefusedSvg_ShowsAnAlert_AndKeepsThePath(string svg, string message)
    {
        var editor = RenderEditor();
        editor.Find("#e-path").Input("M 0 0 L 10 0 L 5 10 Z");

        editor.Find("#e-svg").Change(svg);

        editor.Find(".marker-shape-editor details [role='alert']").TextContent.Trim().Should().Be(message);
        editor.Find("#e-path").GetAttribute("value").Should().Be("M 0 0 L 10 0 L 5 10 Z");
        editor.Find("#e-status").TextContent.Trim().Should().Be("layerStyle.shapes.editor.valid:1|3");
    }

    [Fact]
    public void Editor_Previews_AtEightSixteenAndThirtyTwoPixels_OnALightAndADarkTile()
    {
        var editor = RenderEditor();

        editor.Find("#e-path").Input("M 0 0 L 10 0 L 5 10 Z");

        var tiles = editor.FindAll(".marker-shape-editor-tile");
        tiles.Should().HaveCount(2);
        tiles[0].ClassName.Should().Contain("marker-shape-editor-light");
        tiles[1].ClassName.Should().Contain("marker-shape-editor-dark");
        foreach (var tile in tiles)
        {
            tile.QuerySelectorAll("svg").Select(s => s.GetAttribute("width")).Should().Equal("8", "16", "32");
            tile.QuerySelectorAll("svg").Select(s => s.GetAttribute("viewBox")).Should().Equal("0 0 8 8", "0 0 16 16", "0 0 32 32");
            tile.QuerySelectorAll("svg path").Select(p => p.GetAttribute("d")).Should().Equal(
                SvgPathOutline.Scaled("M -1 -1 L 1 -1 L 0 1 Z", 4, 4, 3.5),
                SvgPathOutline.Scaled("M -1 -1 L 1 -1 L 0 1 Z", 8, 8, 7.5),
                SvgPathOutline.Scaled("M -1 -1 L 1 -1 L 0 1 Z", 16, 16, 15.5));
            tile.QuerySelectorAll("svg path").Select(p => p.GetAttribute("fill-rule")).Should().OnlyContain(r => string.Equals(r, "evenodd", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Editor_Escape_Cancels()
    {
        var cancels = 0;
        var editor = RenderEditor(cancelled: () => cancels++);

        editor.Find(".marker-shape-editor").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        cancels.Should().Be(0);
        editor.Find(".marker-shape-editor").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        cancels.Should().Be(1);
    }

    [Fact]
    public void Editor_CancelAndTheBackdrop_Cancel_AClickInsideStopsThere()
    {
        var cancels = 0;
        var editor = RenderEditor(cancelled: () => cancels++);

        editor.Find(".marker-shape-editor").OuterHtml.Should().Contain("blazor:onclick:stoppropagation");
        editor.Find("#e-cancel").Click();
        editor.Find(".marker-shape-editor-backdrop").Click();

        cancels.Should().Be(2);
    }

    [Fact]
    public void Editor_ANewShapeAtTheCap_IsRefused_WithTheLimitMessage()
    {
        var editor = RenderEditor(libraryCount: ProjectMarkerSymbol.MaxPerProject);
        editor.Find("#e-name").Change("x");

        editor.Find("#e-path").Input("M 0 0 L 10 0 L 5 10 Z");

        SaveDisabled(editor).Should().BeTrue();
        editor.Find("[role='alert']").TextContent.Should().Be("layerStyle.shapes.limit:200");
    }

    [Fact]
    public void Editor_EditingAShape_StartsFromIt_AndKeepsItsId_ANewOutlineANewVersion()
    {
        var saved = new List<ProjectMarkerSymbol>();
        var pin = Pin();
        var editor = RenderEditor(pin, libraryCount: ProjectMarkerSymbol.MaxPerProject, saved: saved);

        editor.Find("#e-title").TextContent.Should().Be("layerStyle.shapes.editor.titleEdit");
        editor.Find("#e-name").GetAttribute("value").Should().Be("Pin");
        editor.Find("#e-path").GetAttribute("value").Should().Be(pin.Outline);
        editor.Find("#e-anchor option[value='bottom']").HasAttribute("selected").Should().BeTrue();
        SaveDisabled(editor).Should().BeFalse("editing is allowed at the cap");

        editor.Find("#e-path").Input("M 0 0 L 10 0 L 4 10 Z");
        editor.Find("#e-anchor").Change("center");
        editor.Find("#e-save").Click();

        var edited = saved.Should().ContainSingle().Subject;
        edited.Id.Should().Be(PinId);
        edited.Version.Should().NotBe(pin.Version);
        edited.Anchor.Should().BeNull();
    }

    [Fact]
    public void Editor_RenamingOnly_KeepsTheVersion()
    {
        var saved = new List<ProjectMarkerSymbol>();
        var recloser = Recloser();
        var editor = RenderEditor(recloser, saved: saved);

        editor.Find("#e-name").Change("Religador");
        editor.Find("#e-save").Click();

        saved.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Id = RecloserId, Name = "Religador", recloser.Outline, recloser.Version });
    }

    // ── MarkerShapeLibraryPanel ─────────────────────────────────────────────────────────────────────────────

    private ProjectLayerScope OpenProjectWith(params ProjectMarkerSymbol[] symbols)
    {
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { TenantDomain = Cemar, LayerId = Guid.NewGuid(), Visible = true, Style = Custom(RecloserId, "#ff0000") }],
            MarkerSymbols = [.. symbols],
        };
        _session.Open(new Project { Id = Guid.NewGuid(), Kind = ProjectKind.General, Name = "General", LayerScope = scope });
        return scope;
    }

    [Fact]
    public void Panel_NoShapes_SaysSo_SessionOnlyWithoutAProject()
    {
        UseWorkspace();

        var panel = Render<MarkerShapeLibraryPanel>();

        panel.Find("#marker-shape-library-empty").TextContent.Should().Be("layerStyle.shapes.empty");
        panel.FindAll("#marker-shape-library-list").Should().BeEmpty();
        panel.Find(".alert[role='note']").TextContent.Should().Be("layerStyle.shapes.sessionOnly");
        panel.Find("#marker-shape-library-new").HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public void Panel_ListsTheShapes_WithTheirPreviewAndUses()
    {
        UseWorkspace();
        OpenProjectWith(Recloser(), Pin());

        var panel = Render<MarkerShapeLibraryPanel>();

        panel.FindAll(".alert[role='note']").Should().BeEmpty();
        var rows = panel.FindAll(".marker-shape-library-row");
        rows.Select(r => r.QuerySelector(".marker-shape-library-name")!.TextContent).Should().Equal("Recloser", "Pin");
        rows[0].QuerySelector(".form-text")!.TextContent.Should().Be("layerStyle.shapes.uses:1");
        rows[1].QuerySelector(".form-text")!.TextContent.Should().Be("layerStyle.shapes.uses:0");
        rows[0].QuerySelector("svg path")!.GetAttribute("fill-rule").Should().Be("evenodd");
        panel.Find($"#marker-shape-edit-{RecloserId:N}").GetAttribute("aria-label").Should().Be("layerStyle.shapes.editNamed:Recloser");
        panel.Find($"#marker-shape-delete-{PinId:N}").GetAttribute("aria-label").Should().Be("layerStyle.shapes.deleteNamed:Pin");
    }

    [Fact]
    public void Panel_New_AddsAShapeToTheEphemeralScope_WithoutAProject()
    {
        var workspace = UseWorkspace();
        var panel = Render<MarkerShapeLibraryPanel>();

        panel.Find("#marker-shape-library-new").Click();
        panel.Find("#marker-shape-library-editor-name").Change("Capacitor");
        panel.Find("#marker-shape-library-editor-template").Change("capacitor");
        panel.Find("#marker-shape-library-editor-save").Click();

        workspace.Ephemeral!.MarkerSymbols.Should().ContainSingle().Which.Name.Should().Be("Capacitor");
        panel.FindAll(".marker-shape-library-row").Should().ContainSingle();
    }

    [Fact]
    public void Panel_Edit_RenamesTheShapeInPlace_KeepingItsIdVersionAndUses()
    {
        UseWorkspace();
        OpenProjectWith(Recloser(), Pin());
        var panel = Render<MarkerShapeLibraryPanel>();

        panel.Find($"#marker-shape-edit-{RecloserId:N}").Click();
        panel.Find("#marker-shape-library-editor-name").GetAttribute("value").Should().Be("Recloser");
        panel.Find("#marker-shape-library-editor-name").Change("Religador");
        panel.Find("#marker-shape-library-editor-save").Click();

        var written = _session.LayerScopeWrites.Should().ContainSingle().Subject;
        written.MarkerSymbols.Select(s => (s.Id, s.Name)).Should().Equal((RecloserId, "Religador"), (PinId, "Pin"));
        written.MarkerSymbols[0].Version.Should().Be(Recloser().Version);
        ProjectMarkerSymbols.UsesOf(written, RecloserId).Should().Be(1);
        panel.FindAll("#marker-shape-library-editor-title").Should().BeEmpty();
    }

    [Fact]
    public void Panel_DeletingAnUnusedShape_IsImmediate()
    {
        UseWorkspace();
        OpenProjectWith(Recloser(), Pin());
        var panel = Render<MarkerShapeLibraryPanel>();

        panel.Find($"#marker-shape-delete-{PinId:N}").Click();

        _session.LayerScopeWrites.Should().ContainSingle().Which.MarkerSymbols.Select(s => s.Id).Should().Equal(RecloserId);
        panel.FindAll(".dialog-backdrop").Should().BeEmpty("nothing to confirm");
    }

    [Fact]
    public void Panel_DeletingAShapeInUse_AsksFirst_ThenItsUsesAreCircles()
    {
        UseWorkspace();
        OpenProjectWith(Recloser(), Pin());
        var panel = Render<MarkerShapeLibraryPanel>();

        panel.Find($"#marker-shape-delete-{RecloserId:N}").Click();

        _session.LayerScopeWrites.Should().BeEmpty("it asks first");
        panel.Find(".dialog-box h6").TextContent.Should().Be("layerStyle.shapes.deleteTitle");
        panel.Find(".dialog-box p").TextContent.Should().Be("layerStyle.shapes.deleteInUse:Recloser|1");
        var buttons = panel.FindAll(".dialog-box button");
        buttons[buttons.Count - 1].Click();

        var written = _session.LayerScopeWrites.Should().ContainSingle().Subject;
        written.MarkerSymbols.Select(s => s.Id).Should().Equal(PinId);
        written.Overrides.Single().Style!.MarkerShape.Should().Be(MarkerShape.Circle);
        written.Overrides.Single().Style!.Color.Should().Be("#ff0000");
        panel.FindAll(".dialog-backdrop").Should().BeEmpty();
    }

    [Fact]
    public void Panel_DeletingAShapeInUse_Cancelled_ChangesNothing()
    {
        UseWorkspace();
        OpenProjectWith(Recloser());
        var panel = Render<MarkerShapeLibraryPanel>();

        panel.Find($"#marker-shape-delete-{RecloserId:N}").Click();
        panel.FindAll(".dialog-box button")[0].Click();

        _session.LayerScopeWrites.Should().BeEmpty();
        panel.FindAll(".dialog-backdrop").Should().BeEmpty();
        panel.FindAll(".marker-shape-library-row").Should().ContainSingle();
    }

    [Fact]
    public void Panel_AtTheCap_DisablesNew_AndSaysWhy()
    {
        UseWorkspace();
        OpenProjectWith([.. Enumerable.Range(0, ProjectMarkerSymbol.MaxPerProject).Select(_ => Symbol(Guid.NewGuid()))]);

        var panel = Render<MarkerShapeLibraryPanel>();

        panel.Find("#marker-shape-library-new").HasAttribute("disabled").Should().BeTrue();
        panel.Markup.Should().Contain("layerStyle.shapes.limit:200");
    }
}
