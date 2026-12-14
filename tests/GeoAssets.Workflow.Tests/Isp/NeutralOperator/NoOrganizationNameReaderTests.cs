using FluentAssertions;
using GeoAssets.NeutralOperator.Application.Organizations;
using Xunit;

namespace GeoAssets.Workflow.Tests.Isp.NeutralOperator;

/// <summary><see cref="NoOrganizationNameReader"/> (XD01-683): a composition that cannot resolve organizations resolves none.</summary>
public sealed class NoOrganizationNameReaderTests
{
    [Fact]
    public async Task GetNamesAsync_AnyIds_AnswersAnEmptyMap()
    {
        var sut = new NoOrganizationNameReader();

        var names = await sut.GetNamesAsync([Guid.NewGuid(), Guid.NewGuid(), Guid.Empty], CancellationToken.None);

        names.Should().BeEmpty();
    }

    [Fact]
    public async Task GetNamesAsync_NoIds_AnswersAnEmptyMap()
    {
        var names = await new NoOrganizationNameReader().GetNamesAsync([], CancellationToken.None);

        names.Should().BeEmpty();
    }
}
