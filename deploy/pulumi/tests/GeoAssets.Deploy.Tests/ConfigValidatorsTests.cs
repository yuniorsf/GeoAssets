using GeoAssets.Deploy.Core.Config;
using Xunit;

namespace GeoAssets.Deploy.Tests;

public sealed class ConfigValidatorsTests
{
    [Fact]
    public void CidrSubnet_And_CidrHost_Match_Staging_And_Production_Layouts()
    {
        // Staging: 10.41.0.0/16
        Assert.Equal("10.41.0.0/22", ConfigValidators.CidrSubnet("10.41.0.0/16", 6, 0));
        Assert.Equal("10.41.4.0/24", ConfigValidators.CidrSubnet("10.41.0.0/16", 8, 4));
        Assert.Equal("10.41.5.0/24", ConfigValidators.CidrSubnet("10.41.0.0/16", 8, 5));
        Assert.Equal("10.41.6.0/24", ConfigValidators.CidrSubnet("10.41.0.0/16", 8, 6));
        Assert.Equal("10.41.3.232", ConfigValidators.CidrHost("10.41.0.0/22", 1000));
        Assert.Equal("10.41.3.233", ConfigValidators.CidrHost("10.41.0.0/22", 1001));

        // Production: 10.40.0.0/16
        Assert.Equal("10.40.3.232", ConfigValidators.CidrHost("10.40.0.0/22", 1000));
        Assert.Equal("10.40.3.233", ConfigValidators.CidrHost("10.40.0.0/22", 1001));

        // AKS DNS service IP
        Assert.Equal("10.245.0.10", ConfigValidators.CidrHost("10.245.0.0/16", 10));
    }

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("10.0.0.0/7")]
    [InlineData("not-a-cidr")]
    [InlineData("10.0.0.1")]
    public void ValidateCidrs_Rejects_OverlyBroad_Or_Invalid_Cidrs(string cidr)
    {
        Assert.Throws<ArgumentException>(() => ConfigValidators.ValidateCidrs([cidr], "test"));
    }

    [Theory]
    [InlineData("10.0.0.0/8")]
    [InlineData("203.0.113.10/32")]
    [InlineData("10.41.0.0/16")]
    public void ValidateCidrs_Accepts_Valid_Cidrs(string cidr)
    {
        ConfigValidators.ValidateCidrs([cidr], "test");
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("tls")]
    [InlineData("kernel")]
    [InlineData("A")]
    [InlineData("COELBA")]
    [InlineData("toolongname1")]
    public void ValidateSiloName_Rejects_Reserved_Or_Invalid_Names(string name)
    {
        Assert.Throws<ArgumentException>(() => ConfigValidators.ValidateSiloName(name));
    }

    [Theory]
    [InlineData("coelba")]
    [InlineData("cemar")]
    [InlineData("silo1")]
    public void ValidateSiloName_Accepts_Valid_Names(string name)
    {
        ConfigValidators.ValidateSiloName(name);
    }

    [Fact]
    public void ValidateDigest_And_ReleaseTag_Enforce_Format()
    {
        ConfigValidators.ValidateReleaseTag("v1.2.3-rc.1");
        Assert.Throws<ArgumentException>(() => ConfigValidators.ValidateReleaseTag("1.2.3"));

        var validDigest = "sha256:" + new string('a', 64);
        ConfigValidators.ValidateDigest(validDigest, "server");
        Assert.Throws<ArgumentException>(() => ConfigValidators.ValidateDigest("sha256:short", "server"));
    }
}
