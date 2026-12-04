using FluentAssertions;
using Xunit;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>XD01-579: the kernel's root, where the host asks who the caller is, from its <c>GeoCoreServer:BaseUrl</c>.</summary>
public sealed class KernelRootAddressTests
{
    [Theory]
    [InlineData("http://geoassets-server:8080/api/geoassets", "http://geoassets-server:8080/")]
    [InlineData("https://localhost:5081/api/geoassets/", "https://localhost:5081/")]
    [InlineData("http://gateway/kernel/api/GeoAssets", "http://gateway/kernel/")]
    public void FromGeoCoreBaseUrl_IsTheAddressWithoutItsApiGeoAssetsSegments(string geoCoreBaseUrl, string expected)
    {
        KernelRootAddress.FromGeoCoreBaseUrl(geoCoreBaseUrl).Should().Be(new Uri(expected));
    }

    [Theory]
    [InlineData("http://geoassets-server:8080")]
    [InlineData("http://geoassets-server:8080/api/identity")]
    [InlineData("ftp://geoassets-server/api/geoassets")]
    [InlineData("geoassets-server/api/geoassets")]
    public void FromGeoCoreBaseUrl_NotAKernelGeoAssetsAddress_Throws(string geoCoreBaseUrl)
    {
        var act = () => KernelRootAddress.FromGeoCoreBaseUrl(geoCoreBaseUrl);

        act.Should().Throw<InvalidOperationException>().WithMessage("*GeoCoreServer:BaseUrl*");
    }
}
