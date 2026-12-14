namespace GeoAssets.IpBilling.Calculation;

/// <summary>
/// Thrown by a Fiscalização/Ofício upload or validation when the order's competência is at or
/// after its Distribuidora's <c>LampDetailRequiredFrom</c> and some lines carry no lamp type and
/// wattage (XD01-320). Nothing was stored or posted.
/// </summary>
public sealed class InspectionLampDetailRequiredException : InvalidOperationException
{
    /// <summary>How many lines <see cref="Exception.Message"/> names before summarizing the rest.</summary>
    public const int MaxLinesInMessage = 20;

    public InspectionLampDetailRequiredException(
        string competencia, string requiredFrom, IReadOnlyList<InspectionLampDetailMissing> missing)
        : base(Describe(competencia, requiredFrom, missing))
    {
        Competencia = competencia;
        RequiredFrom = requiredFrom;
        Missing = missing;
    }

    public InspectionLampDetailRequiredException()
    {
        Competencia = string.Empty;
        RequiredFrom = string.Empty;
        Missing = [];
    }

    public InspectionLampDetailRequiredException(string message) : base(message)
    {
        Competencia = string.Empty;
        RequiredFrom = string.Empty;
        Missing = [];
    }

    public InspectionLampDetailRequiredException(string message, Exception innerException)
        : base(message, innerException)
    {
        Competencia = string.Empty;
        RequiredFrom = string.Empty;
        Missing = [];
    }

    public string Competencia { get; }

    public string RequiredFrom { get; }

    public IReadOnlyList<InspectionLampDetailMissing> Missing { get; }

    private static string Describe(string competencia, string requiredFrom, IReadOnlyList<InspectionLampDetailMissing> missing)
    {
        ArgumentNullException.ThrowIfNull(missing);

        var named = missing.Take(MaxLinesInMessage).Select(m => m.RowNumber is { } row
            ? $"row {row} ({m.CodigoInstalacao})"
            : $"{m.CodigoInstalacao} (group {m.OperationGroup})");
        var rest = missing.Count > MaxLinesInMessage ? $" and {missing.Count - MaxLinesInMessage} more" : string.Empty;

        return $"Lamp type and wattage are required on every line from competência {requiredFrom} " +
               $"(this order: {competencia}); {missing.Count} line(s) have none: {string.Join(", ", named)}{rest}.";
    }
}
