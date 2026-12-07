using FluentAssertions;
using GeoAssets.NeutralOperator.Modules;
using Xunit;

namespace GeoAssets.Server.Tests.Architecture;

/// <summary>
/// The NeutralOperator vertical left the kernel (XD01-382, AC3/AC5): no kernel type — nothing of <c>GeoAssets.Server</c> outside its
/// <c>GeoAssets.Server.Modules</c> quarantine — names any <c>GeoAssets.NeutralOperator*</c> namespace (the module library included), and
/// the kernel reference ratchet holds no entry at all since XD01-385 (SlaGuard left <c>Program</c>). Since XD01-404 (the kernel-hosted
/// module removed) the kernel assembly does not even reference a <c>GeoAssets.NeutralOperator*</c> assembly.
/// </summary>
[Trait("Category", "Architecture")]
public sealed class NeutralOperatorExtractionArchitectureTests
{
    private const string NeutralOperatorNamespace = "GeoAssets.NeutralOperator";

    private static IReadOnlyDictionary<string, IReadOnlySet<string>> Violations() =>
        KernelReferenceScanner.FindForbiddenReferences(
            typeof(GeoAssetsRestApiExtensions).Assembly.GetTypes().Where(KernelReferenceRatchet.IsKernelType),
            KernelReferenceRatchet.IsForbidden);

    [Fact]
    public void ForbiddenPrefixes_CoverEveryNeutralOperatorNamespace_TheModuleLibraryIncluded()
    {
        KernelReferenceRatchet.IsForbidden(typeof(NeutralOperatorModule)).Should().BeTrue("GeoAssets.NeutralOperator.Modules is the vertical's");
        KernelReferenceRatchet.IsForbidden(typeof(GeoAssets.NeutralOperator.Domain.Occupancy.PoleOccupancyEntry)).Should().BeTrue();
        KernelReferenceRatchet.IsForbidden(typeof(GeoAssets.NeutralOperator.Application.SharedUse.SharedUseOrderTypes)).Should().BeTrue();
        KernelReferenceRatchet.IsForbidden(typeof(GeoAssets.NeutralOperator.Persistence.NeutralOperatorDbContext)).Should().BeTrue();
        KernelReferenceRatchet.ForbiddenNamespacePrefixes.Should().Contain(NeutralOperatorNamespace);
    }

    [Fact]
    public void NoKernelType_ReferencesAnyNeutralOperatorNamespace()
    {
        var offenders = Violations()
            .Where(owner => owner.Value.Any(reference => reference.StartsWith(NeutralOperatorNamespace + ".", StringComparison.Ordinal)))
            .Select(owner => $"{owner.Key} -> {string.Join(", ", owner.Value.Where(r => r.StartsWith(NeutralOperatorNamespace + ".", StringComparison.Ordinal)))}")
            .ToList();

        offenders.Should().BeEmpty("the kernel carries no NeutralOperator type or call (ADR-001 invariant I1); the vertical runs in GeoAssets.NeutralOperator.Server");
    }

    [Fact]
    public void TheKernelAssembly_ReachesNoNeutralOperatorAssembly_NotEvenFromItsModuleQuarantine()
    {
        KernelReferenceRatchet.ForbiddenAssemblyPrefixes.Should().Contain(NeutralOperatorNamespace);
        typeof(GeoAssetsRestApiExtensions).Assembly.GetReferencedAssemblies().Select(a => a.Name!)
            .Should().NotContain(name => name.StartsWith(NeutralOperatorNamespace, StringComparison.Ordinal), "XD01-404 removed the kernel-hosted module");
        KernelReferenceRatchet.FindForbiddenAssemblyReferences(typeof(GeoAssetsRestApiExtensions).Assembly).Should().BeEmpty();
    }

    [Fact]
    public async Task TheKernelsProjectFile_HasNoNeutralOperatorProjectReference()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln"))) directory = directory.Parent;
        directory.Should().NotBeNull();

        var project = await File.ReadAllTextAsync(Path.Combine(directory!.FullName, "apps", "GeoAssets.Server", "GeoAssets.Server.csproj"));

        project.Should().NotContain("NeutralOperator");
    }

    [Fact]
    public void KernelReferenceAllowlist_IsEmpty_AndNoKernelTypeViolates()
    {
        KernelReferenceRatchet.Allowlist.Should().BeEmpty();
        Violations().Should().BeEmpty("no kernel type names a forbidden namespace any more (XD01-385)");
    }
}
