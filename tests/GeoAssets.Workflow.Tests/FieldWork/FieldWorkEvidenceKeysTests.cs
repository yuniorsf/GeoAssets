using FluentAssertions;
using GeoAssets.FieldService.FieldWork;
using Xunit;

namespace GeoAssets.Workflow.Tests.FieldWork;

/// <summary>XD01-652: every order's evidence key is derived from the host's signing key, its organization and the order.</summary>
public sealed class FieldWorkEvidenceKeysTests
{
    private const string SigningKey = "a-signing-key-of-at-least-thirty-two-chars";
    private static readonly Guid Organization = Guid.Parse("c0e1ba00-0000-4000-8000-000000000652");

    [Fact]
    public void Derive_IsStable_AndDiffersPerOrderOrganizationAndSigningKey()
    {
        var key = FieldWorkEvidenceKeys.Derive(SigningKey, Organization, "fw-1");

        FieldWorkEvidenceKeys.Derive(SigningKey, Organization, "fw-1").Should().Be(key);
        FieldWorkEvidenceKeys.Derive(SigningKey, Organization, "fw-2").Should().NotBe(key);
        FieldWorkEvidenceKeys.Derive(SigningKey, Guid.NewGuid(), "fw-1").Should().NotBe(key);
        FieldWorkEvidenceKeys.Derive(SigningKey + "!", Organization, "fw-1").Should().NotBe(key);
        Convert.FromBase64String(key).Should().HaveCount(32);
    }

    [Fact]
    public void Derive_WithoutASigningKeyOrOrder_Throws()
    {
        var noKey = () => FieldWorkEvidenceKeys.Derive("", Organization, "fw-1");
        var noOrder = () => FieldWorkEvidenceKeys.Derive(SigningKey, Organization, "");

        noKey.Should().Throw<ArgumentException>();
        noOrder.Should().Throw<ArgumentException>();
    }
}
