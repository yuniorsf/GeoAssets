using System.Runtime.InteropServices;

namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>One field read by <see cref="ProtobufReader"/> (XD01-505): a varint's <see cref="Value"/>, or a length-delimited field's <see cref="Payload"/>.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ProtobufField(int Number, int WireType, ulong Value, ReadOnlyMemory<byte> Payload);
