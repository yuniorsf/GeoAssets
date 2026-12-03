using System.Runtime.InteropServices;
using GeoAssets.Ingestion.Model;

namespace GeoAssets.Ingestion.Resolution;

/// <summary>
/// XD01-455: the compact id of an electrical node (<see cref="ElementReference.NodeKey"/>): the deterministic id of
/// the source key (profile, <see cref="Namespace"/>, node key), i.e. the SHA-256-based UUID of
/// <see cref="DeterministicFeatureId"/>.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct NodeId(Guid Value)
{
    public const string Namespace = "node";

    public static NodeId For(string profileId, string nodeKey) =>
        new(FeatureIdentity.For(new SourceKey(profileId, Namespace, nodeKey)).Value);
}
