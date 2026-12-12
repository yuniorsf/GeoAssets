using FluentAssertions;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Services.FieldWork;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.FieldWork;

/// <summary>XD01-650: which contractors and technicians a field-work order may be dispatched to.</summary>
public sealed class ContractorDispatchOptionsTests
{
    private static readonly Guid Coelba = new("c0e1ba00-0000-4000-8000-000000000650");
    private static readonly Guid Bimbo = new("b1b00000-0000-4000-8000-000000000650");
    private static readonly Guid Acme = new("acee0000-0000-4000-8000-000000000650");
    private static readonly Guid Other = new("07e70000-0000-4000-8000-000000000650");

    private static OrganizationGrantDto Grant(Guid grantee, string? resourceType = "ServiceOrder", string[]? orderTypes = null, bool active = true) =>
        new(Guid.NewGuid(), grantee, Coelba, resourceType, null, ["serviceorders:view"], null, null, "admin", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), active)
        {
            OrderTypeIds = orderTypes ?? [],
        };

    private static ContractedUserDto User(Guid organization, string name, string? objectId, string? organizationName = null) =>
        new(Guid.NewGuid(), name, $"{name}@test", organization, organizationName) { ExternalObjectId = objectId };

    [Fact]
    public void TheContractorsAreThoseGrantedServiceOrdersOfTheType_EachWithItsSignedInUsers()
    {
        var options = ContractorDispatchOptions.Build(
            Coelba, "field-work",
            [Grant(Bimbo, orderTypes: ["field-work"]), Grant(Acme, resourceType: null)],
            [User(Bimbo, "Tiago", "oid-tiago", "BIMBO"), User(Bimbo, "Ana", "oid-ana", "BIMBO"), User(Bimbo, "Nova", null, "BIMBO"),
             User(Acme, "Zé", "oid-ze", "ACME"), User(Other, "Outsider", "oid-out", "OTHER")]);

        options.Select(o => o.Name).Should().Equal("ACME", "BIMBO");
        options.Single(o => o.OrganizationId == Bimbo).Technicians.Select(t => t.ObjectId).Should().Equal("oid-ana", "oid-tiago");
        options.Single(o => o.OrganizationId == Acme).Technicians.Should().ContainSingle().Which.DisplayName.Should().Be("Zé");
    }

    [Fact]
    public void GrantsForAnotherTypeOrResource_InactiveOnes_AndTheOrganizationItself_AreLeftOut()
    {
        var options = ContractorDispatchOptions.Build(
            Coelba, "field-work",
            [Grant(Bimbo, orderTypes: ["pole-census"]), Grant(Acme, resourceType: "Feature"), Grant(Other, active: false), Grant(Coelba)],
            [User(Bimbo, "Tiago", "oid-tiago", "BIMBO"), User(Acme, "Zé", "oid-ze", "ACME")]);

        options.Should().BeEmpty();
    }

    [Fact]
    public void AContractorWithoutNamedUsers_IsNamedByItsId_AndHasNoTechnicians()
    {
        var options = ContractorDispatchOptions.Build(Coelba, "field-work-cto-repair", [Grant(Bimbo)], []);

        options.Should().ContainSingle().Which.Should().BeEquivalentTo(new { OrganizationId = Bimbo, Name = Bimbo.ToString() });
        options[0].Technicians.Should().BeEmpty();
    }
}
