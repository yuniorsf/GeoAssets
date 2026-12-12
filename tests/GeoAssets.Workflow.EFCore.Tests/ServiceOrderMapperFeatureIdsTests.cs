using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Xunit;

namespace GeoAssets.Workflow.EFCore.Tests;

/// <summary>
/// XD01-661: a new order's features are stored whether it carries them whole (<see cref="ServiceOrder.Features"/>) or
/// by id only (<see cref="ServiceOrder.FeatureIds"/>, as the SAP PM and SCADA spawns build it).
/// </summary>
public sealed class ServiceOrderMapperFeatureIdsTests
{
    [Fact]
    public void ToRecord_AnOrderWithIdsOnly_StoresThemAndToDomainReadsThemBack()
    {
        var order = new ServiceOrder { Title = "SAP PM", OrderTypeId = "field-work", FeatureIds = ["pole-1", "pole-2"] };

        var record = ServiceOrderMapper.ToRecord(order);

        record.FeatureIdsJson.Should().Be("""["pole-1","pole-2"]""");
        ServiceOrderMapper.ToDomain(record, childIds: []).FeatureIds.Should().Equal("pole-1", "pole-2");
    }

    [Fact]
    public void ToRecord_AnOrderWithWholeFeatures_StoresTheirIds()
    {
        var order = new ServiceOrder
        {
            Title = "Drawn",
            OrderTypeId = "field-work",
            Features = [new GeoFeature { Id = "pole-3" }],
            FeatureIds = ["ignored"],
        };

        ServiceOrderMapper.ToRecord(order).FeatureIdsJson.Should().Be("""["pole-3"]""");
    }

    [Fact]
    public void ToRecord_AnOrderWithNoFeatures_StoresAnEmptyList()
    {
        ServiceOrderMapper.ToRecord(new ServiceOrder { Title = "None", OrderTypeId = "field-work" }).FeatureIdsJson.Should().Be("[]");
    }
}
