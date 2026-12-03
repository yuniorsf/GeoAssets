using FluentAssertions;
using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Pipeline;
using GeoAssets.Ingestion.Profiles;
using GeoAssets.Ingestion.Resolution;
using GeoAssets.Ingestion.Tests.Fakes;
using Xunit;

namespace GeoAssets.Ingestion.Tests.Resolution;

public sealed class NodeReferenceResolverTests
{
    private const string Profile = "bdgd";

    private static readonly IndexEntry PoleA = new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), 0, 0);
    private static readonly IndexEntry PoleB = new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002"), 100, 0);

    private static readonly LayerDefinition Collecting = new()
    {
        Name = "SSDMT",
        FileStem = "SSDMT",
        Kind = ElementKind.Segment,
        CollectsNodes = true,
        SnapToleranceMeters = 1.0,
    };

    private static readonly LayerDefinition NotCollecting = Collecting with { Name = "OTHER", CollectsNodes = false };

    private static ReferenceIndex Index()
    {
        var index = new ReferenceIndex();
        index.AddKey(new IndexKey("PONNOT", "A"), PoleA);
        index.AddKey(new IndexKey("PONNOT", "B"), PoleB);
        index.AddSnapTarget(PoleA);
        index.AddSnapTarget(PoleB);
        return index;
    }

    private static CanonicalElement Element(params ElementReference[] references) =>
        TestData.Element(new SourceKey(Profile, "SSDMT", "S"), ElementKind.Segment, "MvSegment", TestData.Line((0, 0), (10, 0)), "s", references: references);

    private static ElementReference Keyed(string pole, string? node, ReferenceRole role = ReferenceRole.Start) =>
        new(role, "PONNOT", pole, NodeKey: node);

    private static ElementReference Snapped(double x, double y, string? node, ReferenceRole role = ReferenceRole.Start) =>
        new(role, "PONNOT", null, SnapPoint: TestData.Point(x, y), NodeKey: node);

    private static (NodeReferenceResolver Resolver, IssueLog Issues) Seal(
        ReferenceIndex index, LayerDefinition layer, params CanonicalElement[] elements)
    {
        var nodes = new NodeIndex();
        foreach (var element in elements)
        {
            NodeCollector.Collect(nodes, Profile, element, layer);
        }

        nodes.Seal(index);
        var issues = new IssueLog();
        return (new NodeReferenceResolver(nodes, Profile, issues), issues);
    }

    [Fact]
    public void Resolve_SharedNodeOwnedByTwoElements_ResolvesToTheKeyedStructure()
    {
        var first = Element(Keyed("A", "N1"));
        var second = Element(Snapped(500, 500, "N1"));
        var (resolver, issues) = Seal(Index(), Collecting, first, second);

        var resolved = resolver.Resolve(second.References[0], Collecting);

        resolved.Should().NotBeNull();
        resolved!.TargetFeatureId.Should().Be(PoleA.FeatureIdText);
        resolved.Method.Should().Be(ResolutionMethod.Node);
        resolved.DistanceMeters.Should().BeNull();
        resolved.Reference.Should().BeSameAs(second.References[0]);
        issues.Counts.Should().BeEmpty();
    }

    [Fact]
    public void Resolve_NodeOwnedByMoreThanTwoElements_RaisesNoIssue()
    {
        var elements = new[]
        {
            Element(Keyed("A", "N1")),
            Element(Keyed("A", "N1")),
            Element(Keyed("A", "N1")),
        };
        var (resolver, issues) = Seal(Index(), Collecting, elements);

        resolver.Resolve(elements[0].References[0], Collecting).Should().NotBeNull();
        issues.Counts.Should().BeEmpty();
    }

    [Fact]
    public void Resolve_DanglingNodeWithASingleOwner_WarnsOnceButStillResolves()
    {
        var element = Element(Keyed("A", "N1"));
        var (resolver, issues) = Seal(Index(), Collecting, element);

        var first = resolver.Resolve(element.References[0], Collecting);
        var second = resolver.Resolve(element.References[0], Collecting);

        first!.Method.Should().Be(ResolutionMethod.Node);
        second.Should().NotBeNull();
        issues.Counts[ImportIssueCodes.DanglingNode].Should().Be(1);
        issues.Samples.Single().Severity.Should().Be(IssueSeverity.Warning);
        issues.Samples.Single().Code.Should().Be(ImportIssueCodes.DanglingNode);
    }

    [Fact]
    public void Resolve_DanglingNodesAreReportedOncePerNode()
    {
        var a = Element(Keyed("A", "N1"));
        var b = Element(Keyed("B", "N2"));
        var (resolver, issues) = Seal(Index(), Collecting, a, b);

        resolver.Resolve(a.References[0], Collecting);
        resolver.Resolve(b.References[0], Collecting);
        resolver.Resolve(b.References[0], Collecting);

        issues.Counts[ImportIssueCodes.DanglingNode].Should().Be(2);
    }

    [Fact]
    public void Resolve_AmbiguousNode_WarnsOnceAndFallsThrough()
    {
        var a = Element(Keyed("A", "N1"));
        var b = Element(Keyed("B", "N1"));
        var (resolver, issues) = Seal(Index(), Collecting, a, b);

        resolver.Resolve(a.References[0], Collecting).Should().BeNull();
        resolver.Resolve(b.References[0], Collecting).Should().BeNull();

        issues.Counts[ImportIssueCodes.AmbiguousNode].Should().Be(1);
        issues.Samples.Single().Severity.Should().Be(IssueSeverity.Warning);
    }

    [Fact]
    public void Resolve_UnanchoredNode_ReturnsNull()
    {
        var a = Element(Snapped(500, 500, "N1"));
        var b = Element(Snapped(500, 500, "N1"));
        var (resolver, issues) = Seal(Index(), Collecting, a, b);

        resolver.Resolve(a.References[0], Collecting).Should().BeNull();
        issues.Counts.Should().NotContainKey(ImportIssueCodes.AmbiguousNode);
    }

    [Fact]
    public void Resolve_NodeResolvedByPointVotes_UsesTheNearestStructure()
    {
        var a = Element(Snapped(0.2, 0, "N1"));
        var b = Element(Snapped(0, 0.4, "N1", ReferenceRole.End));
        var (resolver, _) = Seal(Index(), Collecting, a, b);

        resolver.Resolve(a.References[0], Collecting)!.TargetFeatureId.Should().Be(PoleA.FeatureIdText);
    }

    [Fact]
    public void Resolve_ReferenceWithoutANodeKey_IsSkipped()
    {
        var element = Element(Keyed("A", null));
        var (resolver, _) = Seal(Index(), Collecting, element);

        resolver.Resolve(element.References[0], Collecting).Should().BeNull();
    }

    [Fact]
    public void Resolve_GroupAnchorReference_IsSkipped()
    {
        var reference = new ElementReference(ReferenceRole.FedBy, "TRAFO", null, GroupKey: "g", NodeKey: "N1");
        var element = Element(Keyed("A", "N1"), reference);
        var (resolver, _) = Seal(Index(), Collecting, element);

        resolver.Resolve(reference, Collecting).Should().BeNull();
    }

    [Fact]
    public void Resolve_NodeNobodyVotedFor_ReturnsNull()
    {
        var element = Element(Keyed("A", "N1"));
        var (resolver, _) = Seal(Index(), Collecting, element);

        resolver.Resolve(Keyed("A", "N-unknown"), Collecting).Should().BeNull();
    }

    [Fact]
    public void Collect_LayerThatDoesNotCollectNodes_CastsNoVotes()
    {
        var element = Element(Keyed("A", "N1"));
        var (resolver, issues) = Seal(Index(), NotCollecting, element);

        resolver.Resolve(element.References[0], Collecting).Should().BeNull();
        issues.Counts.Should().BeEmpty();
    }

    [Fact]
    public void Collect_ReferenceWithoutKeyOrSnapPoint_CastsNoVote()
    {
        var bare = new ElementReference(ReferenceRole.Start, "PONNOT", null, NodeKey: "N1");
        var element = Element(bare);
        var (resolver, _) = Seal(Index(), Collecting, element);

        resolver.Resolve(bare, Collecting).Should().BeNull();
    }
}
