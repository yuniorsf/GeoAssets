namespace GeoAssets.IpBilling.Oficio;

/// <summary>
/// The stored header of one Ofício order as the <c>GET /api/ip-billing/oficio/{orderId}/header</c> route answers it
/// (XD01-689): what the detail screen shows on open — chiefly the Prefeitura's número — without running a calculation.
/// </summary>
public sealed record OficioHeaderView(
    string ServiceOrderId,
    Guid MunicipioId,
    string Competencia,
    string? NumeroPrefeitura,
    bool IsValidated)
{
    public static OficioHeaderView From(OficioHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        return new OficioHeaderView(
            header.ServiceOrderId, header.MunicipioId, header.Competencia, header.NumeroPrefeitura, header.IsValidated);
    }
}
