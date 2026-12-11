using FluentAssertions;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Services.Offline;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>XD01-652: the device's staged field-work photos are uploaded on sync, refusals kept with their reason.</summary>
public sealed class FieldWorkPhotoUploaderTests
{
    private readonly InMemoryMediaStagingStore _staging = new();
    private readonly InMemoryPhotoFiles _files = new();
    private readonly ScriptedPhotoClient _server = new();
    private readonly FieldWorkPhotoUploader _uploader;

    public FieldWorkPhotoUploaderTests() => _uploader = new FieldWorkPhotoUploader(_staging, _files, _server);

    private async Task<LocalMediaStagingEntry> StagedAsync(string orderId, string stage, int minute, byte marker = 1)
    {
        var id = Guid.NewGuid();
        var path = await _files.SaveAsync(id, [0xFF, 0xD8, 0xFF, marker]);
        var entry = new LocalMediaStagingEntry(
            id, orderId, path, new DateTime(2026, 12, 11, 10, minute, 0, DateTimeKind.Utc), 0, false, stage, "US-EL-014");
        await _staging.StageAsync(entry);
        return entry;
    }

    [Fact]
    public async Task StagedPhotos_AreUploadedOldestFirst_MarkedUploaded_AndTheirOrdersLastRowVersionKept()
    {
        var after = await StagedAsync("fw-1", "After", minute: 30, marker: 3);
        var before = await StagedAsync("fw-1", "Before", minute: 10, marker: 1);
        await StagedAsync("fw-2", "Before", minute: 20, marker: 2);

        var upload = await _uploader.UploadAsync();

        upload.Uploaded.Should().Be(3);
        upload.Failed.Should().Be(0);
        _server.Uploads.Select(u => (u.OrderId, u.Stage)).Should().Equal(("fw-1", "Before"), ("fw-2", "Before"), ("fw-1", "After"));
        _server.Uploads[0].Content.Should().Equal(0xFF, 0xD8, 0xFF, 1);
        upload.RowVersions["fw-1"].Should().Equal([203], "fw-1's last upload answered the third RowVersion");
        upload.RowVersions["fw-2"].Should().Equal([202]);
        _staging.All.Should().OnlyContain(e => e.Uploaded);
        _files.Paths.Should().Contain([before.LocalFilePath, after.LocalFilePath], "the files stay until the order's sync went through");
    }

    [Fact]
    public async Task APhotoTheServerRefuses_StaysOnTheDeviceWithItsReason_AndIsNotSentAgain()
    {
        var photo = await StagedAsync("fw-1", "Before", minute: 10);
        _server.Answer = _ => FieldWorkPhotoUploadOutcome.Failed("The photo is too large.", refused: true);

        var upload = await _uploader.UploadAsync();
        _server.Answer = null;
        var again = await _uploader.UploadAsync();

        upload.Failed.Should().Be(1);
        upload.Errors.Should().ContainSingle().Which.Should().Contain("fw-1").And.Contain("too large");
        again.Uploaded.Should().Be(0);
        _server.Uploads.Should().ContainSingle();
        var kept = _staging.All.Should().ContainSingle().Subject;
        kept.Should().BeEquivalentTo(photo with { UploadAttemptCount = 1, LastError = "The photo is too large.", Refused = true });
        _files.Paths.Should().Contain(photo.LocalFilePath);
        (await _uploader.OrdersWithPhotosToUploadAsync()).Should().BeEmpty("a refused photo is not waiting for upload");
    }

    [Fact]
    public async Task APhotoThatFailsForNow_KeepsItsReason_AndIsSentAgainByTheNextSync()
    {
        await StagedAsync("fw-1", "Before", minute: 10);
        _server.Answer = _ => FieldWorkPhotoUploadOutcome.Failed("Service unavailable.", refused: false);

        await _uploader.UploadAsync();
        (await _uploader.OrdersWithPhotosToUploadAsync()).Should().Equal("fw-1");
        _server.Answer = null;
        var again = await _uploader.UploadAsync();

        again.Uploaded.Should().Be(1);
        _server.Uploads.Should().HaveCount(2);
    }

    [Fact]
    public async Task APhotoWhoseFileIsGone_IsRefusedWithoutReachingTheServer()
    {
        var photo = await StagedAsync("fw-1", "Before", minute: 10);
        await _files.DeleteAsync(photo.LocalFilePath);

        var upload = await _uploader.UploadAsync();

        upload.Failed.Should().Be(1);
        _server.Uploads.Should().BeEmpty();
        _staging.All.Should().ContainSingle().Which.Refused.Should().BeTrue();
    }

    [Fact]
    public async Task ANetworkFailure_ThrowsAndLeavesEveryPhotoStaged()
    {
        await StagedAsync("fw-1", "Before", minute: 10);
        _server.Failure = new HttpRequestException("offline");

        var upload = () => _uploader.UploadAsync();

        await upload.Should().ThrowAsync<HttpRequestException>();
        _staging.All.Should().ContainSingle().Which.Should().Match<LocalMediaStagingEntry>(e => !e.Uploaded && e.LastError == null);
    }

    [Fact]
    public async Task CleanUp_RemovesTheUploadedPhotosOfOrdersWhoseSyncWentThrough_Only()
    {
        var done = await StagedAsync("fw-1", "Before", minute: 10);
        var stillSyncing = await StagedAsync("fw-2", "Before", minute: 11);
        var notUploaded = await StagedAsync("fw-3", "Before", minute: 12);
        await _staging.MarkUploadedAsync(done.Id);
        await _staging.MarkUploadedAsync(stillSyncing.Id);

        var removed = await _uploader.CleanUpAsync(["fw-2"]);

        removed.Should().Be(1);
        _staging.All.Select(e => e.Id).Should().BeEquivalentTo([stillSyncing.Id, notUploaded.Id]);
        _files.Paths.Should().NotContain(done.LocalFilePath).And.Contain([stillSyncing.LocalFilePath, notUploaded.LocalFilePath]);
    }
}
