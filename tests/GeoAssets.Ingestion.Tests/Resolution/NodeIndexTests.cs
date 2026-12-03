using FluentAssertions;
using GeoAssets.Ingestion.Resolution;
using Xunit;

namespace GeoAssets.Ingestion.Tests.Resolution;

public sealed class NodeIndexTests
{
    private const string Profile = "bdgd";

    private static readonly IndexEntry PoleA = new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), 0, 0);
    private static readonly IndexEntry PoleB = new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002"), 100, 0);

    private static ReferenceIndex IndexWithPoles()
    {
        var index = new ReferenceIndex();
        index.AddKey(new IndexKey("PONNOT", "A"), PoleA);
        index.AddKey(new IndexKey("PONNOT", "B"), PoleB);
        index.AddSnapTarget(PoleA);
        index.AddSnapTarget(PoleB);
        return index;
    }

    [Fact]
    public void NodeId_IsDeterministicPerProfileAndKey()
    {
        NodeId.For(Profile, "N1").Should().Be(NodeId.For(Profile, "N1"));
        NodeId.For(Profile, "N1").Should().NotBe(NodeId.For(Profile, "N2"));
        NodeId.For(Profile, "N1").Should().NotBe(NodeId.For("other", "N1"));
        NodeId.For(Profile, "N1").Value.Should().NotBe(Guid.Empty);
    }

    [Fact]
    public void TryGet_BeforeAnyVote_IsFalse()
    {
        var nodes = new NodeIndex();
        nodes.Seal(IndexWithPoles());

        nodes.TryGet(NodeId.For(Profile, "N1"), out _).Should().BeFalse();
    }

    [Fact]
    public void KeyVotes_OneDistinctKey_ResolvesToItsStructureAndCountsOwners()
    {
        var nodes = new NodeIndex();
        var node = NodeId.For(Profile, "N1");
        nodes.AddKeyVote(node, new IndexKey("PONNOT", "A"));
        nodes.AddKeyVote(node, new IndexKey("PONNOT", "A"));
        nodes.AddKeyVote(node, new IndexKey("PONNOT", "A"));
        nodes.Seal(IndexWithPoles());

        nodes.TryGet(node, out var outcome).Should().BeTrue();
        outcome.Status.Should().Be(NodeStatus.Resolved);
        outcome.Structure.Should().Be(PoleA);
        outcome.OwnerCount.Should().Be(3);
    }

    [Fact]
    public void KeyVotes_SeveralDistinctKeys_AreAmbiguous()
    {
        var nodes = new NodeIndex();
        var node = NodeId.For(Profile, "N1");
        nodes.AddKeyVote(node, new IndexKey("PONNOT", "A"));
        nodes.AddKeyVote(node, new IndexKey("PONNOT", "B"));
        nodes.Seal(IndexWithPoles());

        nodes.TryGet(node, out var outcome).Should().BeTrue();
        outcome.Status.Should().Be(NodeStatus.Ambiguous);
        outcome.OwnerCount.Should().Be(2);
    }

    [Fact]
    public void KeyVotes_TakePrecedenceOverPointVotes()
    {
        var nodes = new NodeIndex();
        var node = NodeId.For(Profile, "N1");
        nodes.AddKeyVote(node, new IndexKey("PONNOT", "A"));
        nodes.AddPointVote(node, 100, 0, 1.0);
        nodes.Seal(IndexWithPoles());

        nodes.TryGet(node, out var outcome).Should().BeTrue();
        outcome.Status.Should().Be(NodeStatus.Resolved);
        outcome.Structure.Should().Be(PoleA);
    }

    [Fact]
    public void PointVotes_OnTheSameStructure_Resolve()
    {
        var nodes = new NodeIndex();
        var node = NodeId.For(Profile, "N1");
        nodes.AddPointVote(node, 0.2, 0, 1.0);
        nodes.AddPointVote(node, 0, 0.3, 1.0);
        nodes.Seal(IndexWithPoles());

        nodes.TryGet(node, out var outcome).Should().BeTrue();
        outcome.Status.Should().Be(NodeStatus.Resolved);
        outcome.Structure.Should().Be(PoleA);
        outcome.OwnerCount.Should().Be(2);
    }

    [Fact]
    public void PointVotes_OnDifferentStructures_AreAmbiguous()
    {
        var nodes = new NodeIndex();
        var node = NodeId.For(Profile, "N1");
        nodes.AddPointVote(node, 0, 0, 1.0);
        nodes.AddPointVote(node, 100, 0, 1.0);
        nodes.Seal(IndexWithPoles());

        nodes.TryGet(node, out var outcome).Should().BeTrue();
        outcome.Status.Should().Be(NodeStatus.Ambiguous);
    }

    [Fact]
    public void PointVotes_OutsideEveryTolerance_AreUnanchored()
    {
        var nodes = new NodeIndex();
        var node = NodeId.For(Profile, "N1");
        nodes.AddPointVote(node, 50, 50, 1.0);
        nodes.Seal(IndexWithPoles());

        nodes.TryGet(node, out var outcome).Should().BeTrue();
        outcome.Status.Should().Be(NodeStatus.Unanchored);
        outcome.OwnerCount.Should().Be(1);
    }

    [Fact]
    public void PointVotes_SomeInsideAndSomeOutside_ResolveOnTheOnesInside()
    {
        var nodes = new NodeIndex();
        var node = NodeId.For(Profile, "N1");
        nodes.AddPointVote(node, 50, 50, 1.0);
        nodes.AddPointVote(node, 100.5, 0, 1.0);
        nodes.Seal(IndexWithPoles());

        nodes.TryGet(node, out var outcome).Should().BeTrue();
        outcome.Status.Should().Be(NodeStatus.Resolved);
        outcome.Structure.Should().Be(PoleB);
    }

    [Fact]
    public void Nodes_AreResolvedIndependently()
    {
        var nodes = new NodeIndex();
        var first = NodeId.For(Profile, "N1");
        var second = NodeId.For(Profile, "N2");
        nodes.AddKeyVote(first, new IndexKey("PONNOT", "A"));
        nodes.AddKeyVote(second, new IndexKey("PONNOT", "B"));
        nodes.Seal(IndexWithPoles());

        nodes.TryGet(first, out var a).Should().BeTrue();
        nodes.TryGet(second, out var b).Should().BeTrue();
        a.Structure.Should().Be(PoleA);
        b.Structure.Should().Be(PoleB);
    }
}
