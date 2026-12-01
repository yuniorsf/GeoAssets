using FluentAssertions;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-508 — <see cref="FeatureWriteAnnouncement"/>'s factories and <see cref="FeatureWriteAnnouncer"/>'s identity: a
/// features announcement keeps its ids distinct (ordinal) and in order, a scope or unknown one names none, an unknown one is
/// the shared scope's; an announcer needs an origin, <see cref="FeatureWriteAnnouncer.ForNewReplica"/> gives each replica
/// its own, and <see cref="FeatureWriteAnnouncer.AnnouncementOf"/> answers the whole scope for no ids. No database.
/// </summary>
public sealed class FeatureWriteAnnouncementTests
{
    private static readonly Guid Org = Guid.Parse("0a0b0c0d-0000-4000-8000-000000000508");

    // ── FeatureWriteAnnouncement ──────────────────────────────────────────────

    [Fact]
    public void ForFeatures_KeepsTheFirstOfEachId_InOrder_ComparedOrdinally()
    {
        var announcement = FeatureWriteAnnouncement.ForFeatures("a", Org, ["b", "A", "a", "b", "c", "A"]);

        announcement.Origin.Should().Be("a");
        announcement.OrganizationId.Should().Be(Org);
        announcement.Extent.Should().Be(FeatureWriteExtent.Features);
        announcement.FeatureIds.Should().Equal("b", "A", "a", "c");
    }

    [Fact]
    public void ForFeatures_CopiesTheIds()
    {
        var ids = new List<string> { "f-1" };

        var announcement = FeatureWriteAnnouncement.ForFeatures("a", Org, ids);
        ids.Add("f-2");

        announcement.FeatureIds.Should().Equal("f-1");
    }

    [Fact]
    public void ForFeatures_TheSharedScope_IsGuidEmpty()
    {
        FeatureWriteAnnouncement.ForFeatures("a", Guid.Empty, ["f-1"]).OrganizationId.Should().Be(Guid.Empty);
    }

    [Fact]
    public void ForScope_NamesNoIds()
    {
        var announcement = FeatureWriteAnnouncement.ForScope("a", Org);

        announcement.Should().BeEquivalentTo(new { Origin = "a", OrganizationId = Org, Extent = FeatureWriteExtent.Scope });
        announcement.FeatureIds.Should().BeEmpty();
    }

    [Fact]
    public void Unknown_NamesNoScopeAndNoIds()
    {
        var announcement = FeatureWriteAnnouncement.Unknown("a");

        announcement.Should().BeEquivalentTo(new { Origin = "a", OrganizationId = Guid.Empty, Extent = FeatureWriteExtent.Unknown });
        announcement.FeatureIds.Should().BeEmpty();
    }

    [Fact]
    public void TheFactories_RefuseANullOrigin_AndNullIds()
    {
        FluentActions.Invoking(() => FeatureWriteAnnouncement.ForFeatures(null!, Org, [])).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => FeatureWriteAnnouncement.ForFeatures("a", Org, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => FeatureWriteAnnouncement.ForScope(null!, Org)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => FeatureWriteAnnouncement.Unknown(null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Unknown_AcceptsTheEmptyOrigin_OfAnUnreadablePayload()
    {
        FeatureWriteAnnouncement.Unknown(string.Empty).Origin.Should().BeEmpty();
    }

    // ── FeatureWriteAnnouncer ─────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnAnnouncer_RefusesABlankOrigin(string origin)
    {
        var act = () => new FeatureWriteAnnouncer(origin);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AnAnnouncer_RefusesANullOrigin()
    {
        var act = () => new FeatureWriteAnnouncer(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void AnAnnouncer_KeepsItsOrigin()
    {
        new FeatureWriteAnnouncer("replica-7").Origin.Should().Be("replica-7");
    }

    [Fact]
    public void ForNewReplica_GivesEachReplicaAnOriginOfItsOwn()
    {
        var origins = Enumerable.Range(0, 20).Select(_ => FeatureWriteAnnouncer.ForNewReplica().Origin).ToList();

        origins.Should().OnlyHaveUniqueItems();
        origins.Should().AllSatisfy(origin => origin.Should().MatchRegex("^[0-9a-f]{32}$"));
    }

    [Fact]
    public void AnnouncementOf_Ids_IsAFeaturesAnnouncementOfThisOrigin()
    {
        var announcer = new FeatureWriteAnnouncer("replica-a");

        var announcement = announcer.AnnouncementOf(Org, ["f-1", "f-2", "f-1"]);

        announcement.Should().BeEquivalentTo(new { Origin = "replica-a", OrganizationId = Org, Extent = FeatureWriteExtent.Features });
        announcement.FeatureIds.Should().Equal("f-1", "f-2");
    }

    [Fact]
    public void AnnouncementOf_NoIdList_IsTheWholeScope()
    {
        var announcement = new FeatureWriteAnnouncer("replica-a").AnnouncementOf(Guid.Empty, featureIds: null);

        announcement.Should().BeEquivalentTo(new { Origin = "replica-a", OrganizationId = Guid.Empty, Extent = FeatureWriteExtent.Scope });
    }

    [Fact]
    public void TheMetricNames_AreTheContract()
    {
        FeatureWriteAnnouncer.MeterName.Should().Be("GeoAssets");
        FeatureWriteAnnouncer.SentCounterName.Should().Be("geoassets.feature_cache.announcements.sent");
        FeatureWriteAnnouncer.FeaturesExtent.Should().Be("features");
        FeatureWriteAnnouncer.ScopeExtent.Should().Be("scope");
    }
}
