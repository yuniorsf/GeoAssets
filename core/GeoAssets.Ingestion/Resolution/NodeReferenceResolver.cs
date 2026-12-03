using System.Globalization;
using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Pipeline;
using GeoAssets.Ingestion.Profiles;

namespace GeoAssets.Ingestion.Resolution;

/// <summary>
/// XD01-455: resolves a reference with a <see cref="ElementReference.NodeKey"/> (group-anchor references aside) to the
/// structure that carries its electrical node (<see cref="NodeIndex"/>). A node with at most one owner is reported once
/// as <see cref="ImportIssueCodes.DanglingNode"/> and still resolves; an ambiguous node is reported once as
/// <see cref="ImportIssueCodes.AmbiguousNode"/> and, like an unanchored or unknown node, leaves the reference to the
/// next resolver (both warnings). A node with more than two owners is normal and never reported.
/// </summary>
internal sealed class NodeReferenceResolver(NodeIndex nodes, string profileId, IssueLog issues) : IReferenceResolver
{
    private readonly HashSet<NodeId> _reported = [];

    public ResolvedReference? Resolve(ElementReference reference, LayerDefinition declaringLayer)
    {
        if (string.IsNullOrWhiteSpace(reference.NodeKey) || GroupAnchorKey.IsGroupAnchor(reference))
        {
            return null;
        }

        var key = reference.NodeKey.Trim();
        var node = NodeId.For(profileId, key);
        if (!nodes.TryGet(node, out var outcome))
        {
            return null;
        }

        Report(node, key, outcome);
        return outcome.Status == NodeStatus.Resolved
            ? new ResolvedReference(reference, outcome.Structure.FeatureIdText, ResolutionMethod.Node, DistanceMeters: null)
            : null;
    }

    private void Report(NodeId node, string key, NodeOutcome outcome)
    {
        var ambiguous = outcome.Status == NodeStatus.Ambiguous;
        var dangling = outcome.OwnerCount <= 1;
        if ((!ambiguous && !dangling) || !_reported.Add(node))
        {
            return;
        }

        var subject = new SourceKey(profileId, NodeId.Namespace, key).ToString();
        if (ambiguous)
        {
            issues.Add(
                IssueSeverity.Warning,
                ImportIssueCodes.AmbiguousNode,
                subject,
                string.Create(CultureInfo.InvariantCulture, $"Node {key} is carried by several structures; its {outcome.OwnerCount} terminal(s) fall back to snapping."));
        }

        if (dangling)
        {
            issues.Add(
                IssueSeverity.Warning,
                ImportIssueCodes.DanglingNode,
                subject,
                string.Create(CultureInfo.InvariantCulture, $"Node {key} has {outcome.OwnerCount} owner(s): nothing else connects to it."));
        }
    }
}
