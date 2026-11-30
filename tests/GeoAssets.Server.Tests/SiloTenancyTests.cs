using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GeoAssets.Server.Tests;

/// <summary>
/// XD01-493 — <see cref="SiloTenancy.Read"/>: blank or absent = not a silo; a non-empty GUID (surrounding spaces ignored) =
/// that owning organization; anything else fails the startup, naming the setting.
/// </summary>
public class SiloTenancyTests
{
    private static readonly Guid Owner = Guid.Parse("5110f00d-0000-4000-8000-000000000493");

    [Fact]
    public void Read_Absent_IsNull()
    {
        SiloTenancy.Read(Configuration(null)).Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t \n")]
    public void Read_BlankOrWhitespace_IsNull(string value)
    {
        SiloTenancy.Read(Configuration(value)).Should().BeNull();
    }

    [Theory]
    [InlineData("5110f00d-0000-4000-8000-000000000493")]
    [InlineData("  5110f00d-0000-4000-8000-000000000493  ")]
    [InlineData("5110F00D-0000-4000-8000-000000000493")]
    [InlineData("{5110f00d-0000-4000-8000-000000000493}")]
    [InlineData("5110f00d000040008000000000000493")]
    public void Read_AGuid_IsThatOwningOrganization(string value)
    {
        SiloTenancy.Read(Configuration(value)).Should().Be(new SiloTenancy(Owner));
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("5110f00d-0000-4000-8000")]
    public void Read_NotANonEmptyGuid_ThrowsNamingTheSetting(string value)
    {
        var act = () => SiloTenancy.Read(Configuration(value));

        act.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain(SiloTenancy.Key).And.Contain(value);
    }

    [Fact]
    public void Read_NullConfiguration_Throws()
    {
        var act = () => SiloTenancy.Read(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Key_IsTheTenancySectionsSiloOrganizationId()
    {
        SiloTenancy.Key.Should().Be("GeoAssets:Tenancy:SiloOrganizationId");
    }

    private static IConfiguration Configuration(string? value) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(value is null
                ? []
                : new Dictionary<string, string?>(StringComparer.Ordinal) { [SiloTenancy.Key] = value })
            .Build();
}
