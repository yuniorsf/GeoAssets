using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using Xunit;

namespace GeoAssets.Core.Tests.Services;

public class ProjectResolverTests
{
    private static Project GeneralParent() => new()
    {
        Kind = ProjectKind.General,
        Providers = [new ProjectProviderEntry { Name = "Parent Provider" }],
        AssetTypeScope = new ProjectAssetTypeScope { VisibleAssetTypeIds = [Guid.NewGuid()] },
        LayerScope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = true, SortOrder = 0 }]
        },
        ViewState = new ProjectViewState { Lat = 20.0, Lon = -77.0, Zoom = 5 }
    };

    [Fact]
    public void Resolve_FullyNullUserProject_ResolvesEntirelyFromParent()
    {
        var parent = GeneralParent();
        var userProject = new Project { Kind = ProjectKind.User, ParentProjectId = parent.Id };

        var resolved = ProjectResolver.Resolve(userProject, parent);

        resolved.Providers.Should().BeSameAs(parent.Providers);
        resolved.AssetTypeScope.Should().BeSameAs(parent.AssetTypeScope);
        resolved.LayerScope.Should().BeSameAs(parent.LayerScope);
        resolved.ViewState.Should().BeSameAs(parent.ViewState);
    }

    [Fact]
    public void Resolve_PartiallyOverriddenUserProject_MixesOverriddenAndInheritedScopes()
    {
        var parent = GeneralParent();
        var ownViewState = new ProjectViewState { Lat = 1, Lon = 2, Zoom = 3 };
        var userProject = new Project
        {
            Kind = ProjectKind.User,
            ParentProjectId = parent.Id,
            ViewState = ownViewState
        };

        var resolved = ProjectResolver.Resolve(userProject, parent);

        resolved.ViewState.Should().BeSameAs(ownViewState);
        resolved.Providers.Should().BeSameAs(parent.Providers);
        resolved.AssetTypeScope.Should().BeSameAs(parent.AssetTypeScope);
        resolved.LayerScope.Should().BeSameAs(parent.LayerScope);
    }

    [Fact]
    public void Resolve_FullyOverriddenUserProject_UsesNoneOfTheParentsScopes()
    {
        var parent = GeneralParent();
        var ownProviders = new List<ProjectProviderEntry> { new() { Name = "Own Provider" } };
        var ownAssetTypeScope = new ProjectAssetTypeScope { VisibleAssetTypeIds = [Guid.NewGuid()] };
        var ownLayerScope = new ProjectLayerScope();
        var ownViewState = new ProjectViewState { Lat = 9, Lon = 9, Zoom = 9 };
        var userProject = new Project
        {
            Kind = ProjectKind.User,
            ParentProjectId = parent.Id,
            Providers = ownProviders,
            AssetTypeScope = ownAssetTypeScope,
            LayerScope = ownLayerScope,
            ViewState = ownViewState
        };

        var resolved = ProjectResolver.Resolve(userProject, parent);

        resolved.Providers.Should().BeSameAs(ownProviders);
        resolved.AssetTypeScope.Should().BeSameAs(ownAssetTypeScope);
        resolved.LayerScope.Should().BeSameAs(ownLayerScope);
        resolved.ViewState.Should().BeSameAs(ownViewState);
    }

    [Fact]
    public void Resolve_CopiesIdentityAndOwnershipFieldsFromUserProject_NotFromParent()
    {
        var parent = GeneralParent();
        var userProject = new Project
        {
            Kind = ProjectKind.User,
            ParentProjectId = parent.Id,
            Name = "My Fork",
            OrganizationId = Guid.NewGuid(),
            CreatedByUserId = Guid.NewGuid()
        };

        var resolved = ProjectResolver.Resolve(userProject, parent);

        resolved.Id.Should().Be(userProject.Id);
        resolved.Name.Should().Be("My Fork");
        resolved.OrganizationId.Should().Be(userProject.OrganizationId);
        resolved.CreatedByUserId.Should().Be(userProject.CreatedByUserId);
        resolved.Kind.Should().Be(ProjectKind.User);
        resolved.ParentProjectId.Should().Be(parent.Id);
    }

    // ── Schema v2 LayerScope (XD01-501) ──────────────────────────────────────

    private static ProjectLayerScope V2LayerScope(string tenantDomain) => new()
    {
        Overrides = [new ProjectLayerOverride { TenantDomain = tenantDomain, LayerId = Guid.NewGuid(), Selectable = false }],
        RuleOverrides = [new ProjectRuleOverride { TenantDomain = tenantDomain, RuleId = Guid.NewGuid(), Visible = false }],
        Classifications = [new ProjectClassificationScheme { TenantDomain = tenantDomain, FieldName = "material" }],
        Labels = [new ProjectLabelConfig { TenantDomain = tenantDomain, Enabled = true, TextField = "code" }],
    };

    [Fact]
    public void Resolve_UserProjectInheritingLayerScope_GetsTheParentsWholeV2Scope()
    {
        var parent = GeneralParent();
        parent.LayerScope = V2LayerScope("coelba.local");
        var userProject = new Project { Kind = ProjectKind.User, ParentProjectId = parent.Id };

        var resolved = ProjectResolver.Resolve(userProject, parent);

        resolved.LayerScope.Should().BeSameAs(parent.LayerScope);
        resolved.LayerScope!.RuleOverrides.Should().ContainSingle().Which.Visible.Should().BeFalse();
        resolved.LayerScope.Classifications.Should().ContainSingle();
        resolved.LayerScope.Labels.Should().ContainSingle();
    }

    [Fact]
    public void Resolve_UserProjectWithOwnV2LayerScope_UsesItWholeWithoutMergingTheParents()
    {
        var parent = GeneralParent();
        parent.LayerScope = V2LayerScope("coelba.local");
        var own = V2LayerScope("cemig.local");
        var userProject = new Project { Kind = ProjectKind.User, ParentProjectId = parent.Id, LayerScope = own };

        var resolved = ProjectResolver.Resolve(userProject, parent);

        resolved.LayerScope.Should().BeSameAs(own);
        resolved.LayerScope!.RuleOverrides.Should().OnlyContain(r => r.TenantDomain == "cemig.local");
        resolved.LayerScope.Classifications.Should().OnlyContain(c => c.TenantDomain == "cemig.local");
        resolved.LayerScope.Labels.Should().OnlyContain(l => l.TenantDomain == "cemig.local");
    }

    [Fact]
    public void Resolve_UserProjectWithEmptyOwnLayerScope_OverridesTheParentsWithNothing()
    {
        // An empty (non-null) scope is a local override, not inheritance — the parent's v2 entries must not leak in.
        var parent = GeneralParent();
        parent.LayerScope = V2LayerScope("coelba.local");
        var userProject = new Project
        {
            Kind = ProjectKind.User, ParentProjectId = parent.Id, LayerScope = new ProjectLayerScope(),
        };

        var resolved = ProjectResolver.Resolve(userProject, parent);

        resolved.LayerScope!.Overrides.Should().BeEmpty();
        resolved.LayerScope.RuleOverrides.Should().BeEmpty();
        resolved.LayerScope.Classifications.Should().BeEmpty();
        resolved.LayerScope.Labels.Should().BeEmpty();
    }

    [Fact]
    public void Resolve_CarriesTheUserProjectsSchemaVersion()
    {
        var parent = GeneralParent();
        var userProject = new Project { Kind = ProjectKind.User, ParentProjectId = parent.Id };

        ProjectResolver.Resolve(userProject, parent).SchemaVersion.Should().Be(2);
    }
}
