using GeoAssets.Ingestion.Tests.Fakes;

namespace GeoAssets.Tools.NetworkImport.Tests.Support;

internal sealed class BdgdDelivery : IDisposable
{
    private readonly FileGeodatabaseBuilder _gdb = BdgdTestGdb.Create();

    public string Root => _gdb.Root;

    public string GdbPath => _gdb.GdbPath;

    public void Dispose() => _gdb.Dispose();
}
