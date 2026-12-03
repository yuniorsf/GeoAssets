namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>XD01-455: BDGD layer, table and field names and the key namespaces the mappers read.</summary>
internal static class BdgdFields
{
    public const string ProfileId = "bdgd";

    public const string LayerSsdbt = "SSDBT";
    public const string LayerSsdmt = "SSDMT";
    public const string LayerSsdat = "SSDAT";
    public const string LayerUnsemt = "UNSEMT";
    public const string LayerUnremt = "UNREMT";
    public const string LayerUncrmt = "UNCRMT";
    public const string LayerUntrmt = "UNTRMT";
    public const string LayerPonnot = "PONNOT";
    public const string LayerArat = "ARAT";

    public const string TableCtmt = "CTMT";
    public const string TableCtat = "CTAT";

    public const string NamespacePonnot = LayerPonnot;
    public const string NamespaceUntrmt = LayerUntrmt;

    public const string Id = "COD_ID";
    public const string StartStructure = "PN_CON_1";
    public const string EndStructure = "PN_CON_2";
    public const string Node1 = "PAC_1";
    public const string Node2 = "PAC_2";
    public const string Node3 = "PAC_3";
    public const string Transformer = "UNI_TR_MT";
    public const string MvCircuit = "CTMT";
    public const string HvCircuit = "CTAT";
    public const string StructureType = "TIP_PN";
    public const string UnitType = "TIP_UNID";

    public const string CircuitTension = "TEN_NOM";
    public const string CircuitName = "NOME";
    public const string CircuitSubstation = "SUB";
    public const string CircuitHead = "PAC_INI";

    /// <summary>The <c>COD_ID</c> suffix of the LV connection-branch segments whose PACs are synthetic.</summary>
    public const string SyntheticSuffix = "_C";
}
