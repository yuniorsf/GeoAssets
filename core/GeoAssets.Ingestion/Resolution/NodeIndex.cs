using System.Runtime.InteropServices;

namespace GeoAssets.Ingestion.Resolution;

/// <summary>
/// XD01-455: the pass-1 electrical-node index. Every node reference of a <see cref="Profiles.LayerDefinition.CollectsNodes"/>
/// layer is one owner of its node and votes for the structure carrying it: by key (the structure's index key) or, without
/// one, by point (the nearest snap target within a tolerance). <see cref="Seal"/> decides each node once the reference
/// index is complete: with key votes, one distinct key is <see cref="NodeStatus.Resolved"/> (when indexed, else
/// <see cref="NodeStatus.Unanchored"/>) and several are <see cref="NodeStatus.Ambiguous"/>; otherwise the point votes'
/// distinct nearest structures decide the same way (none = <see cref="NodeStatus.Unanchored"/>).
/// </summary>
internal sealed class NodeIndex
{
    private readonly Dictionary<NodeId, NodeOutcome> _outcomes = [];
    private Dictionary<NodeId, NodeVotes>? _votes = [];
    private Dictionary<NodeId, List<PointVote>>? _points = [];

    public bool IsSealed => _votes is null;

    /// <summary>The nodes voted for (before <see cref="Seal"/>) or decided (after).</summary>
    public int Count => _votes?.Count ?? _outcomes.Count;

    public void AddKeyVote(NodeId node, IndexKey structure)
    {
        ref var votes = ref CollectionsMarshal.GetValueRefOrAddDefault(OpenVotes(), node, out _);
        votes.Owners++;
        if (!votes.HasKey)
        {
            votes.HasKey = true;
            votes.Key = structure;
        }
        else if (!votes.Key.Equals(structure))
        {
            votes.SeveralKeys = true;
        }
    }

    public void AddPointVote(NodeId node, double x, double y, double tolerance)
    {
        ref var votes = ref CollectionsMarshal.GetValueRefOrAddDefault(OpenVotes(), node, out _);
        votes.Owners++;
        ref var points = ref CollectionsMarshal.GetValueRefOrAddDefault(_points!, node, out _);
        (points ??= new List<PointVote>(2)).Add(new PointVote(x, y, tolerance));
    }

    /// <summary>Decides every node against the complete reference <paramref name="index"/>; later calls do nothing.</summary>
    public void Seal(ReferenceIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        if (_votes is null)
        {
            return;
        }

        _outcomes.EnsureCapacity(_votes.Count);
        foreach (var (node, votes) in _votes)
        {
            _outcomes.Add(node, votes.HasKey ? FromKeys(index, votes) : FromPoints(index, _points!.GetValueOrDefault(node), votes.Owners));
        }

        _votes = null;
        _points = null;
    }

    /// <summary>The node's outcome; false before <see cref="Seal"/> or when no reference voted for it.</summary>
    public bool TryGet(NodeId node, out NodeOutcome outcome) => _outcomes.TryGetValue(node, out outcome);

    private Dictionary<NodeId, NodeVotes> OpenVotes() =>
        _votes ?? throw new InvalidOperationException("The node index is sealed; votes must be cast in pass 1.");

    private static NodeOutcome FromKeys(ReferenceIndex index, NodeVotes votes)
    {
        if (votes.SeveralKeys)
        {
            return new NodeOutcome(NodeStatus.Ambiguous, default, votes.Owners);
        }

        return index.TryGet(votes.Key, out var structure)
            ? new NodeOutcome(NodeStatus.Resolved, structure, votes.Owners)
            : new NodeOutcome(NodeStatus.Unanchored, default, votes.Owners);
    }

    private static NodeOutcome FromPoints(ReferenceIndex index, List<PointVote>? points, int owners)
    {
        IndexEntry? found = null;
        foreach (var point in points ?? [])
        {
            if (!index.TryFindNearest(point.X, point.Y, point.Tolerance, out var nearest, out _))
            {
                continue;
            }

            if (found is { } known && known.FeatureId != nearest.FeatureId)
            {
                return new NodeOutcome(NodeStatus.Ambiguous, default, owners);
            }

            found = nearest;
        }

        return found is { } structure
            ? new NodeOutcome(NodeStatus.Resolved, structure, owners)
            : new NodeOutcome(NodeStatus.Unanchored, default, owners);
    }

    [StructLayout(LayoutKind.Auto)]
    private struct NodeVotes
    {
        public int Owners;
        public bool HasKey;
        public bool SeveralKeys;
        public IndexKey Key;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PointVote(double X, double Y, double Tolerance);
}
