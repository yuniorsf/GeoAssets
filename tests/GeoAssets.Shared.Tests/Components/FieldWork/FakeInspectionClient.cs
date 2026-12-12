using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.Shared.Tests.Components.FieldWork;

/// <summary>XD01-645: an <see cref="IFieldWorkInspectionClient"/> answering a set outcome.</summary>
internal sealed class FakeInspectionClient : IFieldWorkInspectionClient
{
    public FieldWorkInspectionOutcome Outcome { get; set; } = new(FieldWorkInspectionResult.Inspected, 12.5m, 125m, 2);

    public List<(string OrderId, byte[] RowVersion)> Inspections { get; } = [];

    public Task<FieldWorkInspectionOutcome> InspectAsync(string orderId, byte[] rowVersion, CancellationToken ct = default)
    {
        Inspections.Add((orderId, rowVersion));
        return Task.FromResult(Outcome);
    }
}
