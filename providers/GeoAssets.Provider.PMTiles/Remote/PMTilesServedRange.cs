using System.Runtime.InteropServices;

namespace GeoAssets.Provider.PMTiles.Remote;

/// <summary>What a valid <c>206</c> serves (XD01-549): <paramref name="BodyLength"/> bytes of an archive of <paramref name="CompleteLength"/>.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PMTilesServedRange(int BodyLength, long CompleteLength);
