using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Pipeline;
using GeoAssets.Ingestion.Profiles;

namespace GeoAssets.Ingestion.Resolution;

/// <summary>
/// Tries each resolver in order (key, then snap, then anchor — or, with <see cref="KeyNodeSnapAnchor"/>, key, then
/// electrical node, then snap, then anchor); the first that resolves wins.
/// </summary>
internal sealed class ReferenceResolverChain(IReadOnlyList<IReferenceResolver> resolvers) : IReferenceResolver
{
    public static ReferenceResolverChain KeySnapAnchor(ReferenceIndex index, IssueLog issues) =>
        new([new KeyReferenceResolver(index), new SnapReferenceResolver(index), new AnchorReferenceResolver(index.Anchors, issues)]);

    /// <summary>XD01-455: key, then electrical node (<see cref="NodeReferenceResolver"/>), then snap, then anchor.</summary>
    public static ReferenceResolverChain KeyNodeSnapAnchor(ReferenceIndex index, string profileId, IssueLog issues) =>
        new(
        [
            new KeyReferenceResolver(index),
            new NodeReferenceResolver(index.Nodes, profileId, issues),
            new SnapReferenceResolver(index),
            new AnchorReferenceResolver(index.Anchors, issues),
        ]);

    public ResolvedReference? Resolve(ElementReference reference, LayerDefinition declaringLayer)
    {
        foreach (var resolver in resolvers)
        {
            var resolved = resolver.Resolve(reference, declaringLayer);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return null;
    }
}
