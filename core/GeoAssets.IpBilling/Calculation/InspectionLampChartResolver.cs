using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Repositories;

namespace GeoAssets.IpBilling.Calculation;

/// <summary>
/// Builds the <see cref="InspectionLampChart"/> a Fiscalização/Ofício conversion uses (XD01-301;
/// shared with the recalculation of XD01-320). Each <c>(lamp code, wattage)</c> named by an entry
/// is looked up in the Distribuidora's chart first, then in the global standard chart
/// (<see cref="LampType"/>/<see cref="LampWattageOption"/>). The standard watts-per-point for
/// points without lamp detail is the mean <c>TotalBilledW</c> of the Distribuidora's chart when it
/// has rows, otherwise of the global standard chart, rounded with <see cref="IpEnergyMath.Round"/>.
/// </summary>
public static class InspectionLampChartResolver
{
    public static async Task<InspectionLampChart> ResolveAsync(
        IDistribuidoraLampWattageReader distribuidoraChart,
        ILampTypeRepository lampTypeRepository,
        Guid? distribuidoraId,
        IReadOnlyList<InspectionPointEntry> entries,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(distribuidoraChart);
        ArgumentNullException.ThrowIfNull(lampTypeRepository);
        ArgumentNullException.ThrowIfNull(entries);

        var standardChart = (await lampTypeRepository.GetAllAsync(ct).ConfigureAwait(false))
            .SelectMany(type => type.WattageOptions.Select(option => (type.Code, Option: option)))
            .ToList();

        var resolved = new Dictionary<(LampTypeCode Code, int WattageW), decimal>();
        foreach (var entry in entries)
        {
            if (entry.LampCode is not { } code || entry.WattageW is not { } wattageW || resolved.ContainsKey((code, wattageW)))
            {
                continue;
            }

            var distribuidoraRow = distribuidoraId is { } id
                ? await distribuidoraChart.FindAsync(id, code, wattageW, ct).ConfigureAwait(false)
                : null;
            if (distribuidoraRow is not null)
            {
                resolved[(code, wattageW)] = distribuidoraRow.TotalBilledW;
                continue;
            }

            var standardRow = standardChart.FirstOrDefault(r => r.Code == code && r.Option.WattageW == wattageW).Option;
            if (standardRow is not null)
            {
                resolved[(code, wattageW)] = standardRow.TotalBilledW;
            }
        }

        var mean = distribuidoraId is { } chartOwnerId
            ? await distribuidoraChart.GetMeanTotalBilledWAsync(chartOwnerId, ct).ConfigureAwait(false)
            : null;
        if (mean is null && standardChart.Count > 0)
        {
            mean = standardChart.Average(r => r.Option.TotalBilledW);
        }

        return new InspectionLampChart(resolved, mean is { } value ? IpEnergyMath.Round(value) : null);
    }
}
