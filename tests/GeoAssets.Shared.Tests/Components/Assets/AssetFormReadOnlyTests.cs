using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Components.Assets;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using GeoAssets.Shared.Tests.TestSupport;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Assets;

/// <summary>
/// XD01-495 — bUnit coverage of <see cref="AssetForm.ReadOnly"/>: the form of a feature on an entry that may not write
/// (a silo without write access) offers no Save, and neither a submit nor <see cref="AssetForm.SaveAsync"/> writes it.
/// </summary>
public sealed class AssetFormReadOnlyTests : BunitContext
{
    private readonly TestAssetProvider _repo = new();
    private readonly List<string> _writes = [];
    private readonly List<GeoFeature> _saved = [];

    private sealed class KeyLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => key;
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    public AssetFormReadOnlyTests()
    {
        Services.AddSingleton<IAssetProvider>(_repo);
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero)));
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());
        Services.AddIdBadgeServices();
        _repo.FeatureAdded += (_, f) => _writes.Add("add:" + f.Id);
        _repo.FeatureUpdated += (_, f) => _writes.Add("update:" + f.Id);
    }

    private static GeoFeature Pole(string id) =>
        new()
        {
            Id = id,
            Geometry = new GeoPoint(-38.5, -12.9),
            Properties = new GeoFeatureProperties { Name = id, AssetTypeId = AssetType.Point.Id.ToString() }
        };

    private IRenderedComponent<AssetForm> Render(GeoFeature feature, bool isNew, bool? readOnly) =>
        Render<AssetForm>(p =>
        {
            p.Add(c => c.Feature, feature)
                .Add(c => c.IsNew, isNew)
                .Add(c => c.OnSave, EventCallback.Factory.Create<GeoFeature>(this, _saved.Add));
            if (readOnly is { } value) p.Add(c => c.ReadOnly, value);
        });

    private static bool HasSave(IRenderedComponent<AssetForm> cut) =>
        cut.FindAll("button[type=submit]").Any(b => b.TextContent.Contains("assets.save", StringComparison.Ordinal));

    [Fact]
    public void By_default_the_form_offers_Save_and_a_submit_writes_the_feature()
    {
        var cut = Render(Pole("p1"), isNew: true, readOnly: null);

        HasSave(cut).Should().BeTrue();
        cut.Find("form").Submit();

        _writes.Should().Equal("add:p1");
        _saved.Should().ContainSingle().Which.Id.Should().Be("p1");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadOnly_hides_Save_but_keeps_Cancel(bool isNew)
    {
        var cut = Render(Pole("p1"), isNew, readOnly: true);

        HasSave(cut).Should().BeFalse();
        cut.FindAll("button[type=submit]").Should().BeEmpty();
        cut.FindAll("button.btn-secondary").Should().ContainSingle()
            .Which.TextContent.Should().Contain("assets.cancel");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadOnly_a_submit_writes_nothing_and_raises_no_save(bool isNew)
    {
        var feature = Pole("p1");
        if (!isNew) _repo.Add(feature);
        _writes.Clear();
        var cut = Render(feature, isNew, readOnly: true);

        cut.Find("form").Submit();

        _writes.Should().BeEmpty();
        _saved.Should().BeEmpty();
        if (isNew) _repo.GetById("p1").Should().BeNull();
    }

    [Fact]
    public async Task ReadOnly_SaveAsync_from_the_context_menu_writes_nothing()
    {
        var feature = Pole("p1");
        _repo.Add(feature);
        _writes.Clear();
        var cut = Render(feature, isNew: false, readOnly: true);

        await cut.InvokeAsync(() => cut.Instance.SaveAsync());

        _writes.Should().BeEmpty();
        _saved.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadOnly_a_save_leaves_the_held_feature_untouched(bool isNew)
    {
        var feature = Pole("p1");
        var updatedAt = feature.Properties.UpdatedAt;
        var createdAt = feature.Properties.CreatedAt;
        var cut = Render(feature, isNew, readOnly: true);

        await cut.InvokeAsync(() => cut.Instance.SaveAsync());

        feature.Properties.UpdatedAt.Should().Be(updatedAt);
        feature.Properties.CreatedAt.Should().Be(createdAt);
        feature.Topology.Should().BeEmpty();
    }

    [Fact]
    public void ReadOnly_the_inputs_are_disabled()
    {
        var cut = Render(Pole("p1"), isNew: false, readOnly: true);

        cut.Find("fieldset").HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void Turning_ReadOnly_off_offers_Save_again()
    {
        var cut = Render(Pole("p1"), isNew: false, readOnly: true);
        HasSave(cut).Should().BeFalse();

        cut.Render(p => p.Add(c => c.ReadOnly, false));

        HasSave(cut).Should().BeTrue();
    }
}
