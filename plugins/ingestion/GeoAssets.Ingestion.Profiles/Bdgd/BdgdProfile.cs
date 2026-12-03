using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles.Electric;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>
/// XD01-455: ANEEL's BDGD (Base de Dados Geográfica da Distribuidora), one File Geodatabase per distributor and year.
/// Topology is node-branch: segments reach their structures (<c>PONNOT</c>, indexed by key and snapped to) through
/// <c>PN_CON_1/2</c> and their electrical nodes through <c>PAC_1/2</c>; equipment (<c>UNSEMT</c>, <c>UNREMT</c>,
/// <c>UNCRMT</c>, <c>UNTRMT</c>) has only nodes, each resolved to the structure that carries it, so a switch or a
/// transformer is a branch between two nodes. Every segment and equipment layer votes for its nodes in pass 1. The MV
/// circuit (<c>CTMT</c>) — or, for HV segments, <c>CTAT</c> — is joined for its voltage and name. LV segments are
/// processed first so their <c>FedBy</c> edges attach to the transformers projected after them. The service area
/// (<c>ARAT</c>) bounds every layer's extent.
/// </summary>
public sealed class BdgdProfile : ISourceProfile
{
    private const double SnapToleranceMeters = 1.0;
    private const double LvSnapToleranceMeters = 3.5;

    private static readonly IReadOnlyDictionary<string, string> NoAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private static readonly TableJoin MvCircuit = new(
        BdgdFields.TableCtmt,
        BdgdFields.MvCircuit,
        BdgdFields.Id,
        [BdgdFields.CircuitTension, BdgdFields.CircuitName, BdgdFields.CircuitSubstation, BdgdFields.CircuitHead]);

    private static readonly TableJoin HvCircuit = new(
        BdgdFields.TableCtat,
        BdgdFields.HvCircuit,
        BdgdFields.Id,
        [BdgdFields.CircuitTension, BdgdFields.CircuitName]);

    private readonly Dictionary<string, ILayerMapper> _mappers = new(StringComparer.OrdinalIgnoreCase)
    {
        [BdgdFields.LayerSsdbt] = new SsdbtLayerMapper(),
        [BdgdFields.LayerSsdmt] = new SsdmtLayerMapper(),
        [BdgdFields.LayerSsdat] = new SsdatLayerMapper(),
        [BdgdFields.LayerUnsemt] = new UnsemtLayerMapper(),
        [BdgdFields.LayerUnremt] = new UnremtLayerMapper(),
        [BdgdFields.LayerUncrmt] = new UncrmtLayerMapper(),
        [BdgdFields.LayerUntrmt] = new UntrmtLayerMapper(),
        [BdgdFields.LayerPonnot] = new PonnotLayerMapper(),
    };

    public string Id => BdgdFields.ProfileId;

    public DeliveryFormat Format => DeliveryFormat.FileGeodatabase;

    public string? AreaLayer => BdgdFields.LayerArat;

    public IReadOnlyList<LayerDefinition> Layers { get; } =
    [
        Segments(BdgdFields.LayerSsdbt, 10, LvSnapToleranceMeters),
        Segments(BdgdFields.LayerSsdmt, 20, SnapToleranceMeters) with { Joins = [MvCircuit] },
        Segments(BdgdFields.LayerSsdat, 20, SnapToleranceMeters) with { Joins = [HvCircuit] },
        Devices(BdgdFields.LayerUnsemt, 30),
        Devices(BdgdFields.LayerUnremt, 30),
        Devices(BdgdFields.LayerUncrmt, 30),
        Devices(BdgdFields.LayerUntrmt, 35) with
        {
            IndexKeys = [new IndexKeyDefinition(BdgdFields.NamespaceUntrmt, BdgdFields.Id)],
        },
        Layer(BdgdFields.LayerPonnot, ElementKind.Structure, 40, SnapToleranceMeters) with
        {
            IndexKeys = [new IndexKeyDefinition(BdgdFields.NamespacePonnot, BdgdFields.Id)],
            SnapTarget = true,
        },
    ];

    public IReadOnlyList<AssetClassDefinition> AssetClasses => ElectricAssetClasses.All;

    public IReadOnlyDictionary<string, string> FallbackFieldAliases(string layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return NoAliases;
    }

    public ILayerMapper MapperFor(string layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return _mappers.TryGetValue(layer, out var mapper)
            ? mapper
            : throw new KeyNotFoundException($"The {BdgdFields.ProfileId} profile has no layer '{layer}'.");
    }

    private static LayerDefinition Segments(string name, int order, double tolerance) =>
        Layer(name, ElementKind.Segment, order, tolerance) with { CollectsNodes = true, MatchEndpointsByProximity = true };

    private static LayerDefinition Devices(string name, int order) =>
        Layer(name, ElementKind.Device, order, SnapToleranceMeters) with { CollectsNodes = true, Joins = [MvCircuit] };

    private static LayerDefinition Layer(string name, ElementKind kind, int order, double tolerance) => new()
    {
        Name = name,
        FileStem = name,
        Kind = kind,
        SnapToleranceMeters = tolerance,
        ProcessingOrder = order,
    };
}
