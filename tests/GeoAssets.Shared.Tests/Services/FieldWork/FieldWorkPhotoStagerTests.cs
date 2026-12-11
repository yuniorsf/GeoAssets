using FluentAssertions;
using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.Evidence;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Tests.Services.Offline;
using GeoAssets.Workflow.Orders;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.FieldWork;

/// <summary>XD01-652: a captured photo is kept on the device for upload, and the device's order names it.</summary>
public sealed class FieldWorkPhotoStagerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 15, 30, 0, TimeSpan.Zero);
    private readonly InMemoryServiceOrderStore _orders = new();
    private readonly InMemoryMediaStagingStore _staging = new();
    private readonly InMemoryPhotoFiles _files = new();
    private readonly FieldWorkPhotoStager _stager;

    public FieldWorkPhotoStagerTests() => _stager = new FieldWorkPhotoStager(_orders, _staging, _files, new FakeTimeProvider(Now));

    [Fact]
    public async Task AStagedPhoto_IsWrittenAndStagedWithItsStageAndItem_AndNamedInTheOrdersPhotoEvidence()
    {
        await _orders.UpsertAsync(new ServiceOrder { Id = "fw-1", Title = "fw-1", OrderTypeId = FieldWorkOrderTypes.FieldWorkId, Status = FieldWorkStatus.InProgress });
        byte[] bytes = [0xFF, 0xD8, 0xFF, 0x42];

        var entry = await _stager.StageAsync("fw-1", new EvidenceCaptureResult(bytes, "sig-1"), PhotoGatingStage.During, "US-EL-014");

        entry.Should().BeEquivalentTo(new { ServiceOrderId = "fw-1", Stage = "During", ItemCode = "US-EL-014", Uploaded = false, CapturedAtUtc = Now.UtcDateTime });
        _staging.All.Should().ContainSingle().Which.Should().Be(entry);
        (await _files.ReadAsync(entry.LocalFilePath)).Should().Equal(bytes);
        var order = (await _orders.GetAsync("fw-1"))!;
        ServiceOrderPhotoEvidenceAttributes.ReadEvidenceStages(order.Attributes)
            .Should().Equal(("US-EL-014", PhotoGatingStage.During, "sig-1"));
    }

    [Fact]
    public async Task APhotoOfAnOrderNotOnTheDevice_IsRefused_AndNothingIsWritten()
    {
        var stage = () => _stager.StageAsync("missing", new EvidenceCaptureResult([0xFF, 0xD8, 0xFF], "sig"), PhotoGatingStage.Before, "US-EL-014");

        await stage.Should().ThrowAsync<KeyNotFoundException>();
        _staging.All.Should().BeEmpty();
        _files.Paths.Should().BeEmpty();
    }
}
