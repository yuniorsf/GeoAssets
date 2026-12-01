using System.Text;
using FluentAssertions;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-508 — <see cref="FeatureWriteNotifications"/>, the <c>NOTIFY</c> payload of a feature write announcement: the exact
/// JSON of each extent, a lossless round trip (origin, scope — the shared one included — and the ids, distinct and in
/// order), the <see cref="FeatureWriteNotifications.MaxPayloadBytes"/> boundary counted in UTF-8 bytes (a features payload
/// one byte over it is sent as its whole scope), and every unreadable payload decoding as
/// <see cref="FeatureWriteExtent.Unknown"/>. No database.
/// </summary>
public sealed class FeatureWriteNotificationsTests
{
    private static readonly Guid Org = Guid.Parse("0a0b0c0d-0000-4000-8000-000000000508");
    private const string OrgN = "0a0b0c0d000040008000000000000508";
    private const string SharedN = "00000000000000000000000000000000";

    // ── The contract ──────────────────────────────────────────────────────────

    [Fact]
    public void TheChannel_AndTheLimit_AreTheContract()
    {
        FeatureWriteNotifications.Channel.Should().Be("geoassets_feature_writes");
        FeatureWriteNotifications.MaxPayloadBytes.Should().Be(7_000).And.BeLessThan(8_000, "PostgreSQL refuses a payload of 8,000 bytes or more");
    }

    [Fact]
    public void Encode_Features_WritesOriginScopeAndIds()
    {
        var payload = FeatureWriteNotifications.Encode(FeatureWriteAnnouncement.ForFeatures("replica-a", Org, ["f-1", "f-2"]));

        payload.Should().Be($$"""{"o":"replica-a","s":"{{OrgN}}","i":["f-1","f-2"]}""");
    }

    [Fact]
    public void Encode_Scope_WritesOriginAndScope_WithoutIds()
    {
        var payload = FeatureWriteNotifications.Encode(FeatureWriteAnnouncement.ForScope("replica-a", Org));

        payload.Should().Be($$"""{"o":"replica-a","s":"{{OrgN}}"}""");
    }

    [Fact]
    public void Encode_TheSharedScope_IsAllZeros()
    {
        var payload = FeatureWriteNotifications.Encode(FeatureWriteAnnouncement.ForFeatures("replica-a", Guid.Empty, ["f-1"]));

        payload.Should().Be($$"""{"o":"replica-a","s":"{{SharedN}}","i":["f-1"]}""");
    }

    [Fact]
    public void Encode_Unknown_WritesOnlyTheOriginAndTheMarker()
    {
        FeatureWriteNotifications.Encode(FeatureWriteAnnouncement.Unknown("replica-a")).Should().Be("""{"o":"replica-a","x":1}""");
    }

    [Fact]
    public void Encode_AScopeAnnouncementCarryingIds_DropsThem()
    {
        var announcement = new FeatureWriteAnnouncement("replica-a", Org, FeatureWriteExtent.Scope, ["ignored"]);

        FeatureWriteNotifications.Encode(announcement).Should().Be($$"""{"o":"replica-a","s":"{{OrgN}}"}""");
    }

    [Fact]
    public void Encode_Null_Throws()
    {
        var act = () => FeatureWriteNotifications.Encode(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── Round trips ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Features_RoundTrip_KeepingTheIdsInOrder(bool shared)
    {
        var scope = shared ? Guid.Empty : Org;
        string[] ids = ["z-last", "a-first", "M-mixed", "m-mixed", "id with \"quotes\" and \\ slashes"];

        var decoded = RoundTrip(FeatureWriteAnnouncement.ForFeatures("replica-a", scope, ids));

        decoded.Origin.Should().Be("replica-a");
        decoded.OrganizationId.Should().Be(scope);
        decoded.Extent.Should().Be(FeatureWriteExtent.Features);
        decoded.FeatureIds.Should().Equal(ids);
    }

    [Fact]
    public void Features_RoundTrip_Distinct()
    {
        var decoded = RoundTrip(FeatureWriteAnnouncement.ForFeatures("replica-a", Org, ["b", "a", "b", "c", "a"]));

        decoded.FeatureIds.Should().Equal("b", "a", "c");
    }

    [Fact]
    public void AFeaturesAnnouncementOfNoIds_RoundTripsAsNoIds()
    {
        var decoded = RoundTrip(FeatureWriteAnnouncement.ForFeatures("replica-a", Org, []));

        decoded.Extent.Should().Be(FeatureWriteExtent.Features);
        decoded.FeatureIds.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Scope_RoundTrips(bool shared)
    {
        var scope = shared ? Guid.Empty : Org;

        var decoded = RoundTrip(FeatureWriteAnnouncement.ForScope("replica-b", scope));

        decoded.Should().BeEquivalentTo(new { Origin = "replica-b", OrganizationId = scope, Extent = FeatureWriteExtent.Scope });
        decoded.FeatureIds.Should().BeEmpty();
    }

    [Fact]
    public void Unknown_RoundTrips_KeepingItsOrigin()
    {
        var decoded = RoundTrip(FeatureWriteAnnouncement.Unknown("replica-c"));

        decoded.Should().BeEquivalentTo(new { Origin = "replica-c", OrganizationId = Guid.Empty, Extent = FeatureWriteExtent.Unknown });
        decoded.FeatureIds.Should().BeEmpty();
    }

    [Fact]
    public void MultiByteIds_RoundTrip_Unchanged()
    {
        string[] ids = ["poste-ção-1", "日本-2", "emoji-🛰-3"];

        RoundTrip(FeatureWriteAnnouncement.ForFeatures("réplica-ñ", Org, ids)).Should().BeEquivalentTo(
            new { Origin = "réplica-ñ", Extent = FeatureWriteExtent.Features, FeatureIds = ids },
            options => options.WithStrictOrdering());
    }

    // ── The payload limit ─────────────────────────────────────────────────────

    [Fact]
    public void APayloadOfExactlyTheLimit_IsSentWithItsIds()
    {
        var ids = IdsForPayloadOf(FeatureWriteNotifications.MaxPayloadBytes);

        var payload = FeatureWriteNotifications.Encode(FeatureWriteAnnouncement.ForFeatures("replica-a", Org, ids));

        Encoding.UTF8.GetByteCount(payload).Should().Be(FeatureWriteNotifications.MaxPayloadBytes);
        var decoded = FeatureWriteNotifications.Decode(payload);
        decoded.Extent.Should().Be(FeatureWriteExtent.Features);
        decoded.FeatureIds.Should().Equal(ids);
    }

    [Fact]
    public void APayloadOneByteOverTheLimit_IsSentAsItsWholeScope()
    {
        var ids = IdsForPayloadOf(FeatureWriteNotifications.MaxPayloadBytes + 1);
        Encoding.UTF8.GetByteCount(ExpectedFeaturesPayload("replica-a", ids)).Should().Be(FeatureWriteNotifications.MaxPayloadBytes + 1);

        var payload = FeatureWriteNotifications.Encode(FeatureWriteAnnouncement.ForFeatures("replica-a", Org, ids));

        payload.Should().Be($$"""{"o":"replica-a","s":"{{OrgN}}"}""");
        FeatureWriteNotifications.Decode(payload).Should().BeEquivalentTo(
            new { Origin = "replica-a", OrganizationId = Org, Extent = FeatureWriteExtent.Scope });
    }

    [Fact]
    public void ManyIds_AreSentAsTheWholeScope_NeverOverTheLimit()
    {
        var ids = Enumerable.Range(0, 1_000).Select(i => $"{i:D6}-{new string('x', 29)}").ToArray();

        var payload = FeatureWriteNotifications.Encode(FeatureWriteAnnouncement.ForFeatures("replica-a", Guid.Empty, ids));

        Encoding.UTF8.GetByteCount(payload).Should().BeLessThanOrEqualTo(FeatureWriteNotifications.MaxPayloadBytes);
        FeatureWriteNotifications.Decode(payload).Should().BeEquivalentTo(
            new { OrganizationId = Guid.Empty, Extent = FeatureWriteExtent.Scope });
    }

    [Fact]
    public void MultiByteIds_AreCountedInBytes_NotCharacters()
    {
        // 150 ids of 30 two-byte characters: about 5,000 characters of ids, but well over 7,000 bytes however they are written.
        var ids = Enumerable.Range(0, 150).Select(i => $"{i:D3}{new string('ç', 27)}").ToArray();
        ids.Sum(id => id.Length + 3).Should().BeLessThan(FeatureWriteNotifications.MaxPayloadBytes, "counted in characters, it would fit");

        var payload = FeatureWriteNotifications.Encode(FeatureWriteAnnouncement.ForFeatures("replica-a", Org, ids));

        Encoding.UTF8.GetByteCount(payload).Should().BeLessThanOrEqualTo(FeatureWriteNotifications.MaxPayloadBytes);
        FeatureWriteNotifications.Decode(payload).Extent.Should().Be(FeatureWriteExtent.Scope);
    }

    // ── Unreadable payloads ───────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("\"a string\"")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"o":"replica-a"}""")]
    [InlineData("""{"s":"0a0b0c0d000040008000000000000508"}""")]
    [InlineData("""{"o":5,"s":"0a0b0c0d000040008000000000000508"}""")]
    [InlineData("""{"o":"replica-a","s":"not-a-guid"}""")]
    [InlineData("""{"o":"replica-a","s":"0a0b0c0d-0000-4000-8000-000000000508"}""")]
    [InlineData("""{"o":"replica-a","s":null}""")]
    [InlineData("""{"o":"replica-a","s":7}""")]
    [InlineData("""{"o":"replica-a","s":"0a0b0c0d000040008000000000000508","i":"f-1"}""")]
    [InlineData("""{"o":"replica-a","s":"0a0b0c0d000040008000000000000508","i":[1]}""")]
    [InlineData("""{"o":"replica-a","s":"0a0b0c0d000040008000000000000508","i":[null]}""")]
    [InlineData("""{"o":"replica-a","s":"0a0b0c0d000040008000000000000508","i":["f-1"]""")]
    public void Decode_AnUnreadablePayload_IsUnknown_OfNoOrigin(string payload)
    {
        var decoded = FeatureWriteNotifications.Decode(payload);

        decoded.Should().BeEquivalentTo(new { Origin = string.Empty, OrganizationId = Guid.Empty, Extent = FeatureWriteExtent.Unknown });
        decoded.FeatureIds.Should().BeEmpty();
    }

    [Fact]
    public void Decode_TheUnknownMarker_WinsOverAScope()
    {
        var decoded = FeatureWriteNotifications.Decode($$"""{"o":"replica-a","x":1,"s":"{{OrgN}}","i":["f-1"]}""");

        decoded.Should().BeEquivalentTo(new { Origin = "replica-a", Extent = FeatureWriteExtent.Unknown });
    }

    [Fact]
    public void Decode_ANullOrigin_IsReadAsEmpty()
    {
        FeatureWriteNotifications.Decode($$"""{"o":null,"s":"{{OrgN}}"}""").Should().BeEquivalentTo(
            new { Origin = string.Empty, OrganizationId = Org, Extent = FeatureWriteExtent.Scope });
    }

    [Fact]
    public void Decode_UnknownMembers_AreIgnored()
    {
        var decoded = FeatureWriteNotifications.Decode($$$"""{"v":2,"o":"replica-a","s":"{{{OrgN}}}","i":["f-1"],"extra":{"a":1}}""");

        decoded.Extent.Should().Be(FeatureWriteExtent.Features);
        decoded.FeatureIds.Should().Equal("f-1");
    }

    [Fact]
    public void Decode_Null_Throws()
    {
        var act = () => FeatureWriteNotifications.Decode(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static FeatureWriteAnnouncement RoundTrip(FeatureWriteAnnouncement announcement) =>
        FeatureWriteNotifications.Decode(FeatureWriteNotifications.Encode(announcement));

    /// <summary>The features payload of <paramref name="ids"/> in <see cref="Org"/> from <paramref name="origin"/>, as the contract writes it (ASCII ids).</summary>
    private static string ExpectedFeaturesPayload(string origin, IEnumerable<string> ids)
    {
        var quoted = string.Join(',', ids.Select(id => '"' + id + '"'));
        return $$"""{"o":"{{origin}}","s":"{{OrgN}}","i":[{{quoted}}]}""";
    }

    /// <summary>ASCII ids (distinct) whose features payload from <c>replica-a</c> in <see cref="Org"/> is exactly <paramref name="bytes"/> bytes.</summary>
    private static string[] IdsForPayloadOf(int bytes)
    {
        var ids = new List<string>();
        while (Encoding.UTF8.GetByteCount(ExpectedFeaturesPayload("replica-a", ids)) + 3 + 75 < bytes)
            ids.Add($"{ids.Count:D6}-{new string('x', 29)}");

        // The last id fills the payload to the byte: its two quotes and a comma, plus its own length.
        var remaining = bytes - Encoding.UTF8.GetByteCount(ExpectedFeaturesPayload("replica-a", ids)) - 3;
        ids.Add("last-" + new string('y', remaining - 5));
        return [.. ids];
    }
}
