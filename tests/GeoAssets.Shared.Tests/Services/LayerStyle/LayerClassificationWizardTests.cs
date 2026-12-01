using FluentAssertions;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-506 — <see cref="LayerClassificationWizard"/>: its defaults and the state read from an existing scheme;
/// <see cref="LayerClassificationWizard.ComputeAsync"/> against a fake client (success, each failure, a source with no
/// server, cancellation, truncation); palette, size ramp and custom colors applied to the draft's scheme.
/// </summary>
public sealed class LayerClassificationWizardTests
{
    private const string Coelba = StyleFixtures.Coelba;
    private readonly StyleFixtures _f = new();
    private readonly FakeClassificationClient _client = new();

    private AttributeClassification Categories(bool truncated = false) => new(
        _f.Pole.Id.ToString(), "material", AttributeClassificationMethod.UniqueValues, 12, truncated,
        [AttributeClass.Category("wood", 7), AttributeClass.Category("steel", 5)]);

    private LayerStyleSource SiloSource() =>
        LayerStyleSources.Find([_f.Remote(Coelba)], new LayerLegendItemKey(Coelba, _f.Pole.Id))!;

    private static ProjectClassificationScheme ExistingScheme(int classes, string paletteId = "", double? min = null, double? max = null) => new()
    {
        FieldName = "height",
        Method = ProjectClassificationMethod.Quantiles,
        PaletteId = paletteId,
        MinSize = min,
        MaxSize = max,
        Classes = [.. Enumerable.Range(0, classes).Select(i => new ProjectClassificationClass { Label = $"c{i}", Color = "#000000" })],
    };

    // ── State ────────────────────────────────────────────────────────────────

    [Fact]
    public void New_WithoutAScheme_HasTheDefaults()
    {
        var wizard = new LayerClassificationWizard(null);

        wizard.Field.Should().BeEmpty();
        wizard.Method.Should().Be(ProjectClassificationMethod.UniqueValues);
        wizard.ClassCount.Should().Be(5);
        wizard.PaletteId.Should().Be(LayerStylePalettes.Set2Id);
        wizard.Graduated.Should().BeFalse();
        wizard.MinSize.Should().Be(LayerClassificationWizard.DefaultMinSize);
        wizard.MaxSize.Should().Be(LayerClassificationWizard.DefaultMaxSize);
        wizard.IsBusy.Should().BeFalse();
        wizard.Failure.Should().BeNull();
        wizard.Truncated.Should().BeFalse();
        wizard.TotalCount.Should().BeNull();
        wizard.CanCompute.Should().BeFalse("no field is chosen");
    }

    [Fact]
    public void New_FromAScheme_ReadsItsFieldMethodClassesPaletteAndRamp()
    {
        var wizard = new LayerClassificationWizard(ExistingScheme(3, LayerStylePalettes.BluesId, 2, 20));

        wizard.Field.Should().Be("height");
        wizard.Method.Should().Be(ProjectClassificationMethod.Quantiles);
        wizard.ClassCount.Should().Be(3);
        wizard.PaletteId.Should().Be(LayerStylePalettes.BluesId);
        wizard.Graduated.Should().BeTrue();
        wizard.MinSize.Should().Be(2);
        wizard.MaxSize.Should().Be(20);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(30, 12)]
    public void New_FromAScheme_ClampsItsClassCount(int classes, int expected)
    {
        new LayerClassificationWizard(ExistingScheme(classes)).ClassCount.Should().Be(expected);
    }

    [Fact]
    public void New_FromASchemeWithoutPaletteOrFullRamp_DefaultsThem()
    {
        var ranges = new LayerClassificationWizard(ExistingScheme(3, paletteId: " ", min: 4));
        var categories = ExistingScheme(3);
        categories.Method = ProjectClassificationMethod.UniqueValues;

        ranges.PaletteId.Should().Be(LayerStylePalettes.ViridisId);
        ranges.Graduated.Should().BeFalse("only one end of the ramp is set");
        ranges.MinSize.Should().Be(4);
        ranges.MaxSize.Should().Be(LayerClassificationWizard.DefaultMaxSize);
        new LayerClassificationWizard(categories).PaletteId.Should().Be(LayerStylePalettes.Set2Id);
    }

    [Theory]
    [InlineData("material", true)]
    [InlineData("props.height-m", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("bad/field", false)]
    [InlineData("semi;colon", false)]
    public void CanCompute_FollowsTheEndpointsFieldRules(string field, bool expected)
    {
        new LayerClassificationWizard(null) { Field = field }.CanCompute.Should().Be(expected);
    }

    // ── ComputeAsync ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ComputeAsync_Success_AsksTheSourcesServer_AndWritesTheSchemeIntoTheDraft()
    {
        var source = SiloSource();
        var draft = _f.Draft(tenant: Coelba);
        var wizard = new LayerClassificationWizard(null) { Field = "material", ClassCount = 4, PaletteId = LayerStylePalettes.Set2Id };
        var busyDuringCall = false;
        _client.Respond = () =>
        {
            busyDuringCall = wizard.IsBusy;
            return AttributeClassificationOutcome.Success(Categories());
        };
        using var cts = new CancellationTokenSource();

        var computed = await wizard.ComputeAsync(_client, source, draft, null, cts.Token);

        computed.Should().BeTrue();
        busyDuringCall.Should().BeTrue();
        wizard.IsBusy.Should().BeFalse();
        var call = _client.Calls.Should().ContainSingle().Subject;
        call.BaseAddress.Should().Be(StyleFixtures.BaseAddress);
        call.TenantDomain.Should().Be(Coelba);
        call.AssetTypeId.Should().Be(_f.Pole.Id);
        call.Request.Should().Be(new AttributeClassificationRequest("material", AttributeClassificationMethod.UniqueValues, MaxCategories: 4));
        call.Ct.Should().Be(cts.Token);
        wizard.Failure.Should().BeNull();
        wizard.TotalCount.Should().Be(12);
        wizard.Truncated.Should().BeFalse();
        var scheme = draft.Classification!;
        scheme.TenantDomain.Should().Be(Coelba);
        scheme.AssetTypeId.Should().Be(_f.Pole.Id);
        scheme.Method.Should().Be(ProjectClassificationMethod.UniqueValues);
        scheme.Classes.Select(c => c.Label).Should().Equal("wood", "steel");
        scheme.MinSize.Should().BeNull("the ramp is not graduated");
    }

    [Fact]
    public async Task ComputeAsync_Graduated_WritesTheRampLowestFirst()
    {
        var draft = _f.Draft();
        var wizard = new LayerClassificationWizard(null) { Field = "material", Graduated = true, MinSize = 20, MaxSize = 6 };
        _client.Respond = () => AttributeClassificationOutcome.Success(Categories());

        await wizard.ComputeAsync(_client, _f.KernelSource(), draft, null, CancellationToken.None);

        draft.Classification!.MinSize.Should().Be(6);
        draft.Classification.MaxSize.Should().Be(20);
    }

    [Fact]
    public async Task ComputeAsync_Truncated_IsReported()
    {
        var wizard = new LayerClassificationWizard(null) { Field = "material" };
        _client.Respond = () => AttributeClassificationOutcome.Success(Categories(truncated: true));

        await wizard.ComputeAsync(_client, _f.KernelSource(), _f.Draft(), null, CancellationToken.None);

        wizard.Truncated.Should().BeTrue();
    }

    [Fact]
    public async Task ComputeAsync_AFailureAfterATruncatedSuccess_ClearsTheTruncationAndTheTotal()
    {
        var wizard = new LayerClassificationWizard(null) { Field = "material" };
        _client.Respond = () => AttributeClassificationOutcome.Success(Categories(truncated: true));
        await wizard.ComputeAsync(_client, _f.KernelSource(), _f.Draft(), null, CancellationToken.None);

        _client.Respond = () => AttributeClassificationOutcome.Failed(AttributeClassificationFailure.Timeout, "slow");
        await wizard.ComputeAsync(_client, _f.KernelSource(), _f.Draft(), null, CancellationToken.None);

        wizard.Failure.Should().Be(AttributeClassificationFailure.Timeout);
        wizard.Truncated.Should().BeFalse();
        wizard.TotalCount.Should().BeNull();
    }

    [Theory]
    [InlineData(AttributeClassificationFailure.InvalidRequest)]
    [InlineData(AttributeClassificationFailure.NonNumeric)]
    [InlineData(AttributeClassificationFailure.Unavailable)]
    [InlineData(AttributeClassificationFailure.Timeout)]
    [InlineData(AttributeClassificationFailure.Failed)]
    [InlineData(AttributeClassificationFailure.Unreachable)]
    public async Task ComputeAsync_Failure_IsReported_AndTheDraftsSchemeKept(AttributeClassificationFailure failure)
    {
        var existing = ExistingScheme(3);
        var draft = _f.Draft();
        draft.Classification = existing;
        var wizard = new LayerClassificationWizard(existing);
        _client.Respond = () => AttributeClassificationOutcome.Failed(failure, "detail");

        var computed = await wizard.ComputeAsync(_client, _f.KernelSource(), draft, null, CancellationToken.None);

        computed.Should().BeFalse();
        wizard.Failure.Should().Be(failure);
        wizard.FailureDetail.Should().Be("detail");
        wizard.IsBusy.Should().BeFalse();
        draft.Classification.Should().BeSameAs(existing);
    }

    [Fact]
    public async Task ComputeAsync_AfterAFailure_ASuccessClearsIt()
    {
        var wizard = new LayerClassificationWizard(null) { Field = "material" };
        _client.Respond = () => AttributeClassificationOutcome.Failed(AttributeClassificationFailure.Timeout, "slow");
        await wizard.ComputeAsync(_client, _f.KernelSource(), _f.Draft(), null, CancellationToken.None);
        _client.Respond = () => AttributeClassificationOutcome.Success(Categories());

        (await wizard.ComputeAsync(_client, _f.KernelSource(), _f.Draft(), null, CancellationToken.None)).Should().BeTrue();

        wizard.Failure.Should().BeNull();
        wizard.FailureDetail.Should().BeNull();
    }

    [Fact]
    public async Task ComputeAsync_ASourceWithNoServer_IsUnavailable_WithoutAsking()
    {
        var draft = _f.Draft();
        var wizard = new LayerClassificationWizard(null) { Field = "material" };

        var computed = await wizard.ComputeAsync(_client, _f.PlainSource(), draft, null, CancellationToken.None);

        computed.Should().BeFalse();
        wizard.Failure.Should().Be(AttributeClassificationFailure.Unavailable);
        _client.Calls.Should().BeEmpty();
        draft.Classification.Should().BeNull();
    }

    [Fact]
    public async Task ComputeAsync_Cancelled_Throws_AndIsNoLongerBusy()
    {
        var draft = _f.Draft();
        var wizard = new LayerClassificationWizard(null) { Field = "material" };
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => wizard.ComputeAsync(_client, _f.KernelSource(), draft, null, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        wizard.IsBusy.Should().BeFalse();
        draft.Classification.Should().BeNull();
    }

    [Fact]
    public async Task ComputeAsync_NullArguments_Throw()
    {
        var wizard = new LayerClassificationWizard(null) { Field = "material" };
        var source = _f.KernelSource();
        var draft = _f.Draft();

        await FluentActions.Awaiting(() => wizard.ComputeAsync(null!, source, draft, null, CancellationToken.None)).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => wizard.ComputeAsync(_client, null!, draft, null, CancellationToken.None)).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => wizard.ComputeAsync(_client, source, null!, null, CancellationToken.None)).Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public void Accept_AnOutcomeWithNeitherClassesNorFailure_IsFailed()
    {
        var wizard = new LayerClassificationWizard(null);

        wizard.Accept(new AttributeClassificationOutcome(null, null), _f.Draft(), null).Should().BeFalse();

        wizard.Failure.Should().Be(AttributeClassificationFailure.Failed);
    }

    // ── Palette, sizes, custom colors ────────────────────────────────────────

    [Fact]
    public void SetPalette_RecolorsTheDraftsScheme()
    {
        var draft = _f.Draft();
        var wizard = new LayerClassificationWizard(null) { Field = "material" };
        wizard.Accept(AttributeClassificationOutcome.Success(Categories()), draft, null);

        wizard.SetPalette(LayerStylePalettes.YlOrRdId, draft);

        wizard.PaletteId.Should().Be(LayerStylePalettes.YlOrRdId);
        draft.Classification!.PaletteId.Should().Be(LayerStylePalettes.YlOrRdId);
        draft.Classification.Classes.Select(c => c.Color).Should().Equal(LayerStylePalettes.Colors(LayerStylePalettes.YlOrRdId, 2));
    }

    [Fact]
    public void SetPalette_WithoutAScheme_OnlyChoosesIt()
    {
        var draft = _f.Draft();
        var wizard = new LayerClassificationWizard(null);

        wizard.SetPalette(LayerStylePalettes.BluesId, draft);

        wizard.PaletteId.Should().Be(LayerStylePalettes.BluesId);
        draft.Classification.Should().BeNull();
    }

    [Fact]
    public void ApplySizes_GraduatedOrderedElseCleared_NoSchemeNoOp()
    {
        var draft = _f.Draft();
        var wizard = new LayerClassificationWizard(null) { Graduated = true, MinSize = 30, MaxSize = 3 };
        wizard.ApplySizes(draft);
        draft.Classification.Should().BeNull();

        draft.Classification = ExistingScheme(2);
        wizard.ApplySizes(draft);
        draft.Classification.MinSize.Should().Be(3);
        draft.Classification.MaxSize.Should().Be(30);

        wizard.Graduated = false;
        wizard.ApplySizes(draft);
        draft.Classification.MinSize.Should().BeNull();
        draft.Classification.MaxSize.Should().BeNull();
    }

    [Fact]
    public void MarkCustomColors_MakesThePaletteCustom()
    {
        var draft = _f.Draft();
        draft.Classification = ExistingScheme(2, LayerStylePalettes.ViridisId);
        var wizard = new LayerClassificationWizard(draft.Classification);

        wizard.MarkCustomColors(draft);

        wizard.PaletteId.Should().Be(LayerStylePalettes.CustomId);
        draft.Classification.PaletteId.Should().Be(LayerStylePalettes.CustomId);
        draft.Classification.Classes.Should().OnlyContain(c => c.Color == "#000000", "the colors themselves stay");
    }

    [Fact]
    public void PaletteSizesAndCustom_NullDraft_Throws()
    {
        var wizard = new LayerClassificationWizard(null);

        FluentActions.Invoking(() => wizard.SetPalette("viridis", null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => wizard.ApplySizes(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => wizard.MarkCustomColors(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => wizard.Accept(null!, _f.Draft(), null)).Should().Throw<ArgumentNullException>();
    }
}
