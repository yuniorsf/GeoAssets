using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Repositories;

namespace GeoAssets.IpBilling.Tests.Calculation;

/// <summary>Stores a retroactive window on <see cref="InMemoryFaturamentoRepository"/>'s posting, like the EF store.</summary>
internal sealed class InMemoryWindowWriter(InMemoryFaturamentoRepository faturamentos) : IInspectionPostingWindowWriter
{
    public Task RecordRetroactiveWindowAsync(
        string serviceOrderId, string competencia, InspectionRetroactiveWindow window, CancellationToken ct = default)
    {
        var posting = faturamentos.Postings.FirstOrDefault(p =>
            string.Equals(p.ServiceOrderId, serviceOrderId, StringComparison.Ordinal) &&
            string.Equals(p.Competencia, competencia, StringComparison.Ordinal));
        if (posting is not null)
        {
            posting.RetroactiveDays = window.Days;
            posting.RetroactiveAnchorCompetencia = window.AnchorCompetencia;
        }

        return Task.CompletedTask;
    }
}
