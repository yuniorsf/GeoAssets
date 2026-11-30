using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Providers;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Tests.Services.Rendering;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-495 — <see cref="FeatureEditing"/>: a distributor silo's entry edits and deletes only as far as its write access
/// allows (none = read-only), every other entry as before; a feature the entry doesn't hold is read whole from its server.
/// </summary>
public sealed class FeatureEditingTests
{
    private const string Gateway = "https://gw.example/api/geoassets/";
    private const string Coelba = "coelba.local";

    private static readonly FeatureWriteAccess Granted = new(true, null);

    private static KernelLayerProvider Silo(SiloFeatureWriteAccess access) =>
        new(KernelLayerProvider.Kernel, Gateway, Coelba) { WriteAccess = access };

    private static GeoFeature Pole(string id) =>
        new() { Id = id, Geometry = new GeoPoint(-38.5, -12.9), Properties = new GeoFeatureProperties { Name = id } };

    // ── CanEdit / CanDelete ───────────────────────────────────────────────────

    [Fact]
    public void The_kernels_REST_entry_may_edit_and_delete_whatever_its_write_access_says()
    {
        var kernel = new KernelLayerProvider { WriteAccess = SiloFeatureWriteAccess.None };

        FeatureEditing.CanEdit(kernel).Should().BeTrue();
        FeatureEditing.CanDelete(kernel).Should().BeTrue();
    }

    [Fact]
    public void A_provider_that_is_not_remote_may_edit_and_delete()
    {
        var local = new TestAssetProvider();

        FeatureEditing.CanEdit(local).Should().BeTrue();
        FeatureEditing.CanDelete(local).Should().BeTrue();
    }

    [Fact]
    public void A_silo_without_write_access_is_read_only()
    {
        var silo = Silo(SiloFeatureWriteAccess.None);

        FeatureEditing.CanEdit(silo).Should().BeFalse();
        FeatureEditing.CanDelete(silo).Should().BeFalse();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_silo_edits_and_deletes_as_far_as_its_write_access_grants(bool edit, bool delete)
    {
        var silo = Silo(new SiloFeatureWriteAccess(
            edit ? Granted : FeatureWriteAccess.None,
            delete ? Granted : FeatureWriteAccess.None));

        FeatureEditing.CanEdit(silo).Should().Be(edit);
        FeatureEditing.CanDelete(silo).Should().Be(delete);
    }

    [Fact]
    public void A_silo_access_limited_to_some_scopes_still_offers_the_tools()
    {
        var scoped = new FeatureWriteAccess(true, ["scope-1"]);
        var silo = Silo(new SiloFeatureWriteAccess(scoped, scoped));

        FeatureEditing.CanEdit(silo).Should().BeTrue("the provider refuses an uncovered feature itself (XD01-494)");
        FeatureEditing.CanDelete(silo).Should().BeTrue();
    }

    [Fact]
    public void A_silos_write_access_is_read_through_the_decorator_chain()
    {
        var readOnly = new ValidatingAssetProvider(Silo(SiloFeatureWriteAccess.None));
        var editable = new ValidatingAssetProvider(Silo(new SiloFeatureWriteAccess(Granted, FeatureWriteAccess.None)));

        FeatureEditing.CanEdit(readOnly).Should().BeFalse();
        FeatureEditing.CanDelete(readOnly).Should().BeFalse();
        FeatureEditing.CanEdit(editable).Should().BeTrue();
        FeatureEditing.CanDelete(editable).Should().BeFalse();
    }

    [Fact]
    public void A_silos_access_is_read_live_so_a_refreshed_grant_shows_at_once()
    {
        var silo = Silo(SiloFeatureWriteAccess.None);
        FeatureEditing.CanEdit(silo).Should().BeFalse();

        silo.WriteAccess = new SiloFeatureWriteAccess(Granted, Granted);

        FeatureEditing.CanEdit(silo).Should().BeTrue();
        FeatureEditing.CanDelete(silo).Should().BeTrue();
    }

    [Fact]
    public Task A_null_provider_is_refused()
    {
        FluentActions.Invoking(() => FeatureEditing.CanEdit(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => FeatureEditing.CanDelete(null!)).Should().Throw<ArgumentNullException>();
        return FluentActions.Awaiting(() => FeatureEditing.FindAsync(null!, "a")).Should().ThrowAsync<ArgumentNullException>();
    }

    // ── FindAsync ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_held_feature_is_answered_without_asking_the_server()
    {
        var held = Pole("c");
        var silo = Silo(SiloFeatureWriteAccess.None).With(held).OnServer(Pole("c"));

        var found = await FeatureEditing.FindAsync(silo, "c");

        found.Should().BeSameAs(held);
        silo.RemoteReads.Should().BeEmpty();
    }

    [Fact]
    public async Task A_feature_only_the_server_has_is_read_from_it_and_kept()
    {
        var silo = Silo(SiloFeatureWriteAccess.None).OnServer(Pole("x"));

        var found = await FeatureEditing.FindAsync(silo, "x");

        found!.Id.Should().Be("x");
        silo.RemoteReads.Should().Equal("x");
        silo.GetById("x").Should().BeSameAs(found);
    }

    [Fact]
    public async Task A_feature_neither_has_is_null()
    {
        var silo = Silo(SiloFeatureWriteAccess.None);

        var found = await FeatureEditing.FindAsync(silo, "missing");

        found.Should().BeNull();
        silo.RemoteReads.Should().Equal("missing");
    }

    [Fact]
    public async Task A_provider_that_is_not_remote_answers_only_what_it_holds()
    {
        var local = new TestAssetProvider();
        local.Add(Pole("a"));

        (await FeatureEditing.FindAsync(local, "a"))!.Id.Should().Be("a");
        (await FeatureEditing.FindAsync(local, "b")).Should().BeNull();
    }

    [Fact]
    public async Task The_server_is_reached_through_the_decorator_chain()
    {
        var silo = Silo(SiloFeatureWriteAccess.None).OnServer(Pole("x"));

        var found = await FeatureEditing.FindAsync(new ValidatingAssetProvider(silo), "x");

        found!.Id.Should().Be("x");
        silo.RemoteReads.Should().Equal("x");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task No_id_finds_nothing_and_asks_nobody(string? id)
    {
        var silo = Silo(SiloFeatureWriteAccess.None).OnServer(Pole("x"));

        var found = await FeatureEditing.FindAsync(silo, id!);

        found.Should().BeNull();
        silo.RemoteReads.Should().BeEmpty();
        silo.ByIdReads.Should().BeEmpty();
    }
}
