namespace GeoAssets.IpBilling.FaturamentoLedger;

/// <summary>
/// One skipped row from a batch-load or recarga request (XD01-189), with the legacy-parity
/// reason text ("Faturamento já cadastrado" for batch load's existing-pair skip, "Faturamento
/// inexistente" for recarga's missing-pair skip).
/// </summary>
public sealed record FaturamentoBatchSkip(Guid MunicipioId, string Competencia, string Reason)
{
    /// <summary>The município's name (XD01-683), read with every other município of the batch at once; null when not resolved.</summary>
    public string? MunicipioName { get; init; }

    /// <summary>The município's state code (XD01-683), read with <see cref="MunicipioName"/>; null when not resolved.</summary>
    public string? MunicipioUf { get; init; }
}
