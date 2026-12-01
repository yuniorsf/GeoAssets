using FluentAssertions;
using GeoAssets.Core.Classification;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Provider.PostgreSQL.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-502 — what <see cref="PostgresAttributeClassificationQuery"/> refuses before it reads, over options naming a
/// database that does not exist (so any read would fail otherwise): a null request, a request
/// <see cref="AttributeClassificationRequest.FindDefect"/> refuses, an already-cancelled token (the grants not even read),
/// and missing constructor arguments.
/// </summary>
public sealed class PostgresAttributeClassificationQueryGuardTests
{
    private const string AssetType = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private static readonly DbContextOptions<GeoAssetsDbContext> Unreachable = new DbContextOptionsBuilder<GeoAssetsDbContext>()
        .UseNpgsql("Host=unreachable.invalid;Port=1;Database=none;Username=none;Password=none;Timeout=1", npgsql => npgsql.UseNetTopologySuite())
        .Options;

    private static PostgresAttributeClassificationQuery NewSut(FixedReadGrants? grants = null) =>
        new(Unreachable, new FakeTenantContext(Guid.NewGuid()), TimeProvider.System, grants);

    [Fact]
    public Task ANullRequest_ThrowsArgumentNullException()
    {
        var act = () => NewSut().ClassifyAsync(AssetType, null!, CancellationToken.None);

        return act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("request");
    }

    [Theory]
    [InlineData("", "status", AttributeClassificationMethod.UniqueValues, null, "InvalidAssetTypeId")]
    [InlineData(AssetType, " ", AttributeClassificationMethod.UniqueValues, null, "MissingField")]
    [InlineData(AssetType, "a'b", AttributeClassificationMethod.UniqueValues, null, "InvalidFieldCharacters")]
    [InlineData(AssetType, "status", (AttributeClassificationMethod)9, null, "UnknownMethod")]
    [InlineData(AssetType, "status", AttributeClassificationMethod.Quantiles, 21, "ClassesOutOfRange")]
    public async Task ARequestWithADefect_ThrowsArgumentException_NamingIt(
        string assetTypeId, string field, AttributeClassificationMethod method, int? classes, string defect)
    {
        var grants = new FixedReadGrants();

        var act = () => NewSut(grants).ClassifyAsync(assetTypeId, new AttributeClassificationRequest(field, method, classes), CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain(defect);
        grants.Reads.Should().Be(0);
    }

    [Fact]
    public async Task AnAlreadyCancelledToken_ThrowsOperationCanceledException_BeforeReadingAnything()
    {
        var grants = new FixedReadGrants();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => NewSut(grants).ClassifyAsync(
            AssetType, new AttributeClassificationRequest("status", AttributeClassificationMethod.UniqueValues), cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        grants.Reads.Should().Be(0, "a cancelled request never reads its grants nor the database");
    }

    [Fact]
    public void TheConstructor_RequiresItsOptionsAndClock_NotATenant()
    {
        var noOptions = () => new PostgresAttributeClassificationQuery(null!, null, TimeProvider.System);
        var noClock = () => new PostgresAttributeClassificationQuery(Unreachable, null, null!);
        var noTenant = () => new PostgresAttributeClassificationQuery(Unreachable, null, TimeProvider.System);

        noOptions.Should().Throw<ArgumentNullException>().WithParameterName("dbOptions");
        noClock.Should().Throw<ArgumentNullException>().WithParameterName("timeProvider");
        noTenant.Should().NotThrow();
    }
}
