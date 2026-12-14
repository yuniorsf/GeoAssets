using FluentAssertions;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Models;
using Xunit;

namespace GeoAssets.IpBilling.Tests.Calculation;

/// <summary>Covers <see cref="LampDetailRequirement"/>, <see cref="InspectionLampDetailGuard"/> and
/// <see cref="InspectionLampDetailRequiredException"/> (XD01-320).</summary>
public class LampDetailRequirementTests
{
    private static Distribuidora NewDistribuidora(string? requiredFrom) => new()
    {
        OrganizationId = Guid.NewGuid(),
        Name = "D",
        LampDetailRequiredFrom = requiredFrom,
    };

    private static Municipio NewMunicipio(Guid? distribuidoraId) => new()
    {
        IbgeCode = "3550308",
        DistribuidoraOrganizationId = Guid.NewGuid(),
        DistribuidoraId = distribuidoraId,
    };

    [Theory]
    [InlineData(null, "2027-01", null)]
    [InlineData("", "2027-01", null)]
    [InlineData("2027-02", "2027-01", null)]
    [InlineData("2027-01", "2027-01", "2027-01")]
    [InlineData("2026-12", "2027-01", "2026-12")]
    public void RequiredFrom_ComparesTheCompetencia(string? requiredFrom, string competencia, string? expected) =>
        LampDetailRequirement.RequiredFrom(NewDistribuidora(requiredFrom), competencia).Should().Be(expected);

    [Fact]
    public void RequiredFrom_NoDistribuidora_IsNull() =>
        LampDetailRequirement.RequiredFrom(null, "2027-01").Should().BeNull();

    [Fact]
    public void RequiredFrom_BlankCompetencia_Throws()
    {
        var act = () => LampDetailRequirement.RequiredFrom(null, " ");

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("2027-01", true)]
    [InlineData("2027-12", true)]
    [InlineData("2027-13", false)]
    [InlineData("2027-1", false)]
    [InlineData("27-01-1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidCompetencia(string? value, bool expected) =>
        LampDetailRequirement.IsValidCompetencia(value).Should().Be(expected);

    [Fact]
    public async Task EnsureAsync_MunicipioWithoutDistribuidora_NeverAsksForMissingLines()
    {
        var asked = false;

        await InspectionLampDetailGuard.EnsureAsync(new FakeDistribuidoraReader(), NewMunicipio(null), "2027-01", () =>
        {
            asked = true;
            return [new InspectionLampDetailMissing(2, "c", "g")];
        });

        asked.Should().BeFalse();
    }

    [Fact]
    public async Task EnsureAsync_NotRequiredYet_NeverAsksForMissingLines()
    {
        var distribuidora = NewDistribuidora("2027-02");
        var asked = false;

        await InspectionLampDetailGuard.EnsureAsync(
            new FakeDistribuidoraReader().With(distribuidora), NewMunicipio(distribuidora.Id), "2027-01", () =>
            {
                asked = true;
                return [];
            });

        asked.Should().BeFalse();
    }

    [Fact]
    public Task EnsureAsync_RequiredButEveryLineHasDetail_Passes()
    {
        var distribuidora = NewDistribuidora("2027-01");

        return FluentActions.Invoking(() => InspectionLampDetailGuard.EnsureAsync(
                new FakeDistribuidoraReader().With(distribuidora), NewMunicipio(distribuidora.Id), "2027-01", () => []))
            .Should().NotThrowAsync();
    }

    [Fact]
    public async Task EnsureAsync_RequiredAndLinesMissing_Throws()
    {
        var distribuidora = NewDistribuidora("2027-01");
        InspectionLampDetailMissing[] missing = [new(3, "inst-1", "Acrescimo")];

        var ex = (await FluentActions.Invoking(() => InspectionLampDetailGuard.EnsureAsync(
                new FakeDistribuidoraReader().With(distribuidora), NewMunicipio(distribuidora.Id), "2027-03", () => missing))
            .Should().ThrowAsync<InspectionLampDetailRequiredException>()).Which;

        ex.Competencia.Should().Be("2027-03");
        ex.RequiredFrom.Should().Be("2027-01");
        ex.Missing.Should().Equal(missing);
        ex.Message.Should().Contain("row 3 (inst-1)").And.Contain("2027-01").And.Contain("2027-03");
    }

    [Fact]
    public async Task EnsureAsync_NullArguments_Throw()
    {
        var reader = new FakeDistribuidoraReader();

        await FluentActions.Invoking(() => InspectionLampDetailGuard.EnsureAsync(null!, NewMunicipio(null), "2027-01", () => []))
            .Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Invoking(() => InspectionLampDetailGuard.EnsureAsync(reader, null!, "2027-01", () => []))
            .Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Invoking(() => InspectionLampDetailGuard.EnsureAsync(reader, NewMunicipio(null), "2027-01", null!))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public void MissingRows_NumbersFromTheFirstDataRow()
    {
        string[] rows = ["a", "", "c", ""];

        var missing = InspectionLampDetailGuard.MissingRows<string>(rows, r => r.Length > 0, r => $"inst-{r}", _ => "G");

        missing.Should().Equal(new InspectionLampDetailMissing(3, "inst-", "G"), new InspectionLampDetailMissing(5, "inst-", "G"));
    }

    [Fact]
    public void MissingRows_NullArguments_Throw()
    {
        string[] rows = [];

        FluentActions.Invoking(() => InspectionLampDetailGuard.MissingRows<string>(null!, _ => true, r => r, r => r)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => InspectionLampDetailGuard.MissingRows(rows, null!, r => r, r => r)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => InspectionLampDetailGuard.MissingRows(rows, _ => true, null!, r => r)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => InspectionLampDetailGuard.MissingRows(rows, _ => true, r => r, null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Exception_NamesAtMostTwentyLines_AndLinesWithoutRowByGroup()
    {
        var missing = Enumerable.Range(1, 22).Select(i => new InspectionLampDetailMissing(null, $"inst-{i}", "Retirada")).ToList();

        var ex = new InspectionLampDetailRequiredException("2027-03", "2027-01", missing);

        ex.Message.Should().Contain("inst-20 (group Retirada)").And.NotContain("inst-21").And.Contain("and 2 more").And.Contain("22 line(s)");
    }

    [Fact]
    public void Exception_StandardConstructors_HaveNoMissingLines()
    {
        var inner = new InvalidOperationException("inner");

        new InspectionLampDetailRequiredException().Missing.Should().BeEmpty();
        new InspectionLampDetailRequiredException("m").Message.Should().Be("m");
        var wrapped = new InspectionLampDetailRequiredException("m", inner);
        wrapped.InnerException.Should().BeSameAs(inner);
        wrapped.Competencia.Should().BeEmpty();
        wrapped.RequiredFrom.Should().BeEmpty();
    }
}
