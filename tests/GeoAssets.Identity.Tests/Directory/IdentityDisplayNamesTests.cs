using FluentAssertions;
using GeoAssets.Identity.Directory;
using Xunit;

namespace GeoAssets.Identity.Tests.Directory;

/// <summary>XD01-682: the lookups of <see cref="IdentityDisplayNames"/>, and <see cref="NoIdentityDisplayNameDirectory"/>.</summary>
public sealed class IdentityDisplayNamesTests
{
    private static readonly Guid Coelba = new("c0c0c0c0-0000-4000-8000-000000000682");
    private const string Ada = "a0a0a0a0-0000-4000-8000-000000000682";

    private static IdentityDisplayNames Names() => new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Ada] = "Ada Lovelace" },
        new Dictionary<Guid, string> { [Coelba] = "COELBA" });

    [Fact]
    public void KnownIds_AreNamed()
    {
        Names().UserName(Ada).Should().Be("Ada Lovelace");
        Names().OrganizationName(Coelba).Should().Be("COELBA");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bss-webhook")]
    [InlineData("b0b0b0b0-0000-4000-8000-000000000682")]
    public void UserName_IsNull_ForANullBlankOrUnknownId(string? userId) =>
        Names().UserName(userId).Should().BeNull();

    [Fact]
    public void OrganizationName_IsNull_ForNoneTheEmptyGuidOrAnUnknownId()
    {
        Names().OrganizationName(null).Should().BeNull();
        Names().OrganizationName(Guid.Empty).Should().BeNull();
        Names().OrganizationName(new Guid("d0d0d0d0-0000-4000-8000-000000000682")).Should().BeNull();
    }

    [Fact]
    public void Empty_NamesNothing()
    {
        IdentityDisplayNames.Empty.Users.Should().BeEmpty();
        IdentityDisplayNames.Empty.Organizations.Should().BeEmpty();
        IdentityDisplayNames.Empty.UserName(Ada).Should().BeNull();
        IdentityDisplayNames.Empty.OrganizationName(Coelba).Should().BeNull();
    }

    [Fact]
    public void Request_CapsEachCollectionAt500Ids() =>
        IdentityDisplayNameRequest.MaxIds.Should().Be(500);

    [Fact]
    public async Task NoDirectory_AlwaysAnswersEmpty()
    {
        var directory = new NoIdentityDisplayNameDirectory();

        var names = await directory.ResolveAsync(new IdentityDisplayNameRequest([Ada], [Coelba]));

        names.Users.Should().BeEmpty();
        names.Organizations.Should().BeEmpty();
        names.UserName(Ada).Should().BeNull();
    }
}
