namespace GeoAssets.IpBilling.Calculation;

/// <summary>
/// One Fiscalização/Ofício line without lamp detail where its Distribuidora requires it
/// (XD01-320). <paramref name="RowNumber"/> is the spreadsheet row (1-based, header = 1) at upload,
/// <c>null</c> at validation, where the stored line is named by its installation code and group.
/// </summary>
public sealed record InspectionLampDetailMissing(int? RowNumber, string CodigoInstalacao, string OperationGroup);
