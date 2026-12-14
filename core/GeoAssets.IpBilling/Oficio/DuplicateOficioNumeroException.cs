namespace GeoAssets.IpBilling.Oficio;

/// <summary>
/// Thrown by <see cref="OficioCalculationService"/> when a new Ofício upload's
/// <c>(MunicipioId, NumeroPrefeitura)</c> combination already belongs to a different, still-active
/// <c>ServiceOrder</c> — rejecting by default rather than silently overwriting a financial
/// record, per this ticket's own description (XD01-185). The legitimate correction path is
/// <see cref="OficioCalculationService.SupersedeAsync"/>, which releases the number from the
/// existing order first.
///
/// <para>The structured fields carry the names too (XD01-683): <see cref="MunicipioName"/> and
/// <see cref="ExistingOrderTitle"/>, so a client renders its own localized message without raw ids.
/// <see cref="Exception.Message"/> uses each name it has, falling back to the id only for one it
/// doesn't.</para>
/// </summary>
public sealed class DuplicateOficioNumeroException : InvalidOperationException
{
    private readonly bool _structured;

    public Guid MunicipioId { get; }
    public string NumeroPrefeitura { get; } = string.Empty;
    public string ExistingServiceOrderId { get; } = string.Empty;

    /// <summary>The município's name (XD01-683); null when not known.</summary>
    public string? MunicipioName { get; init; }

    /// <summary>The title of the order that holds the número (XD01-683); null when not known.</summary>
    public string? ExistingOrderTitle { get; init; }

    public DuplicateOficioNumeroException(Guid municipioId, string numeroPrefeitura, string existingServiceOrderId)
        : base(Describe(municipioId.ToString(), numeroPrefeitura, existingServiceOrderId))
    {
        MunicipioId = municipioId;
        NumeroPrefeitura = numeroPrefeitura;
        ExistingServiceOrderId = existingServiceOrderId;
        _structured = true;
    }

    /// <summary>
    /// The município's name and the existing order's title in place of their ids, each where it is known; the
    /// constructor's text otherwise.
    /// </summary>
    public override string Message => _structured && (!string.IsNullOrWhiteSpace(MunicipioName) || !string.IsNullOrWhiteSpace(ExistingOrderTitle))
        ? Describe(
            string.IsNullOrWhiteSpace(MunicipioName) ? MunicipioId.ToString() : MunicipioName,
            NumeroPrefeitura,
            string.IsNullOrWhiteSpace(ExistingOrderTitle) ? ExistingServiceOrderId : ExistingOrderTitle)
        : base.Message;

    private static string Describe(string municipio, string numeroPrefeitura, string order) =>
        $"Município '{municipio}' already has an active Ofício número '{numeroPrefeitura}' on order '{order}'. Supersede it first to reassign the número.";

    public DuplicateOficioNumeroException()
    {
    }

    public DuplicateOficioNumeroException(string message) : base(message)
    {
    }

    public DuplicateOficioNumeroException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
