using System.Runtime.InteropServices;

namespace GeoAssets.Ingestion.Resolution;

/// <summary>
/// XD01-455: a sealed electrical node: its <see cref="Status"/>, the <see cref="Structure"/> that carries it (when
/// <see cref="NodeStatus.Resolved"/>) and how many references voted for it (its owners).
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct NodeOutcome(NodeStatus Status, IndexEntry Structure, int OwnerCount);
