using FluentAssertions;
using GeoAssets.FieldService.Contractors;
using Xunit;

namespace GeoAssets.Workflow.Tests.Contractors;

public class ServiceOrderPhotoEvidenceAttributesTests
{
    private static Dictionary<string, string> Attributes(params (string Key, string Value)[] pairs)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            dict[key] = value;
        }

        return dict;
    }

    [Fact]
    public void ReadEvidenceStages_Missing_ReturnsEmpty()
    {
        ServiceOrderPhotoEvidenceAttributes.ReadEvidenceStages(Attributes()).Should().BeEmpty();
    }

    [Fact]
    public void ReadEvidenceStages_SingleStage_ParsesItemCodeStageAndHash()
    {
        var attributes = Attributes((ServiceOrderPhotoEvidenceAttributes.EvidenceStagesKey,
            """[{"itemCode":"US-EL-014","stage":"Before","evidenceHash":"c2lnbmF0dXJl"}]"""));

        var stages = ServiceOrderPhotoEvidenceAttributes.ReadEvidenceStages(attributes);

        stages.Should().ContainSingle();
        stages[0].ItemCode.Should().Be("US-EL-014");
        stages[0].Stage.Should().Be(PhotoGatingStage.Before);
        stages[0].EvidenceHash.Should().Be("c2lnbmF0dXJl");
    }

    [Fact]
    public void ReadEvidenceStages_MultipleStages_ParsesAllInOrder()
    {
        var attributes = Attributes((ServiceOrderPhotoEvidenceAttributes.EvidenceStagesKey,
            """[{"itemCode":"US-EL-014","stage":"Before","evidenceHash":"a"},{"itemCode":"US-EL-014","stage":"During","evidenceHash":"b"}]"""));

        var stages = ServiceOrderPhotoEvidenceAttributes.ReadEvidenceStages(attributes);

        stages.Should().HaveCount(2);
        stages[0].Stage.Should().Be(PhotoGatingStage.Before);
        stages[1].Stage.Should().Be(PhotoGatingStage.During);
    }

    [Fact]
    public void ReadEvidenceStages_MalformedJson_Throws()
    {
        var attributes = Attributes((ServiceOrderPhotoEvidenceAttributes.EvidenceStagesKey, "not json"));

        var act = () => ServiceOrderPhotoEvidenceAttributes.ReadEvidenceStages(attributes);

        act.Should().Throw<Exception>();
    }

    [Fact]
    public void ReadEvidenceStages_NullAttributes_Throws()
    {
        var act = () => ServiceOrderPhotoEvidenceAttributes.ReadEvidenceStages(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── XD01-652: the photo upload and the device add a photo to an order's photoEvidenceStages ──

    [Fact]
    public void WithEvidence_AddsTheEntry_KeepingThoseAlreadyThere_AndReadsBackAsWritten()
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ServiceOrderPhotoEvidenceAttributes.EvidenceStagesKey] = """[{"itemCode":"US-EL-014","stage":"Before","evidenceHash":"h-1"}]""",
        };

        attributes[ServiceOrderPhotoEvidenceAttributes.EvidenceStagesKey] =
            ServiceOrderPhotoEvidenceAttributes.WithEvidence(attributes, "US-EL-014", PhotoGatingStage.After, "h-2");

        ServiceOrderPhotoEvidenceAttributes.ReadEvidenceStages(attributes).Should().Equal(
            ("US-EL-014", PhotoGatingStage.Before, "h-1"), ("US-EL-014", PhotoGatingStage.After, "h-2"));
    }

    [Fact]
    public void WithEvidence_OnAnOrderWithoutEvidence_StartsTheList_AndDoesNotRepeatAnIdenticalEntry()
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);

        attributes[ServiceOrderPhotoEvidenceAttributes.EvidenceStagesKey] =
            ServiceOrderPhotoEvidenceAttributes.WithEvidence(attributes, "US-EL-014", PhotoGatingStage.During, "h-1");
        var again = ServiceOrderPhotoEvidenceAttributes.WithEvidence(attributes, "US-EL-014", PhotoGatingStage.During, "h-1");

        again.Should().Be(attributes[ServiceOrderPhotoEvidenceAttributes.EvidenceStagesKey]);
        again.Should().Be("""[{"itemCode":"US-EL-014","stage":"During","evidenceHash":"h-1"}]""");
    }
}
