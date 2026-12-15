using GeoAssets.IpBilling.Models;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.IpBilling.UI.Components;

public partial class FaturamentoLedgerTable
{
    [Parameter] public IReadOnlyList<Faturamento> Rows { get; set; } = [];

    /// <summary>Resolves a município's display label for a row the server didn't name, so this component doesn't
    /// need its own repository dependency — the page already holds the loaded list; null = unknown, shown as
    /// <c>common.unknownMunicipio</c> next to the id's badge (XD01-686), never the raw id.</summary>
    [Parameter] public Func<Guid, string?>? MunicipioLabel { get; set; }

    [Parameter] public EventCallback<Faturamento> OnRecargaRequested { get; set; }

    /// <summary>The row's município name as the server answered it, else the page's label for its id.</summary>
    private string? LabelOf(Faturamento row) =>
        !string.IsNullOrWhiteSpace(row.MunicipioName) ? row.MunicipioName : MunicipioLabel?.Invoke(row.MunicipioId);

    /// <summary>The state code, beside the server's name only — the page's label already carries it.</summary>
    private static string? SecondaryOf(Faturamento row) =>
        !string.IsNullOrWhiteSpace(row.MunicipioName) && !string.IsNullOrWhiteSpace(row.MunicipioUf) ? row.MunicipioUf : null;
}
