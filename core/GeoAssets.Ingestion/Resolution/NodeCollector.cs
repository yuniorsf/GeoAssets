using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles;

namespace GeoAssets.Ingestion.Resolution;

/// <summary>
/// XD01-455: pass 1 for a <see cref="LayerDefinition.CollectsNodes"/> element: each of its references with a
/// <see cref="ElementReference.NodeKey"/> (group-anchor references aside) owns that node and votes for its structure —
/// by key when it has a <see cref="ElementReference.TargetKey"/>, else by its <see cref="ElementReference.SnapPoint"/>
/// at the layer's snap tolerance (a reference with neither casts no vote).
/// </summary>
internal static class NodeCollector
{
    public static void Collect(NodeIndex nodes, string profileId, CanonicalElement element, LayerDefinition layer)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(layer);
        if (!layer.CollectsNodes)
        {
            return;
        }

        foreach (var reference in element.References)
        {
            if (string.IsNullOrWhiteSpace(reference.NodeKey) || GroupAnchorKey.IsGroupAnchor(reference))
            {
                continue;
            }

            var node = NodeId.For(profileId, reference.NodeKey.Trim());
            if (!string.IsNullOrWhiteSpace(reference.TargetKey))
            {
                nodes.AddKeyVote(node, new IndexKey(reference.TargetNamespace, reference.TargetKey.Trim()));
            }
            else if (reference.SnapPoint is { IsEmpty: false } point && double.IsFinite(point.X) && double.IsFinite(point.Y))
            {
                nodes.AddPointVote(node, point.X, point.Y, layer.SnapToleranceMeters);
            }
        }
    }
}
