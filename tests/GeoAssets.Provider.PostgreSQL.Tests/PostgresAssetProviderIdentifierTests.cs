using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Provider.PostgreSQL.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-498: <see cref="PostgresAssetProvider"/> checks every feature it writes against <see cref="GeoFeatureIdentifiers"/>
/// before anything else — an id or asset type id the <c>varchar(36)</c> columns can't hold is a
/// <see cref="GeoFeatureIdentifierException"/>, not the database's <c>value too long</c>, and nothing is written, cached
/// or raised. Each test writes as its own organization (the context's query filter), so a load touches only its rows.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class PostgresAssetProviderIdentifierTests(PostgresContainerFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime SeedTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly string TooLong = new('x', GeoFeatureIdentifiers.MaxLength + 1);

    private readonly Guid _organization = Guid.NewGuid();
    private readonly string _token = $"id{Guid.NewGuid():N}"[..12];
    private int _next;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        var ids = await db.GeoEntities.IgnoreQueryFilters().Where(r => r.OrganizationId == _organization).Select(r => r.Id).ToListAsync();
        await db.GeoEntityAttributes.Where(a => ids.Contains(a.EntityId)).ExecuteDeleteAsync();
        await db.GeoEntities.IgnoreQueryFilters().Where(r => r.OrganizationId == _organization).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Add_AnIdOverTheMaximum_IsRefused_WithNothingWrittenAndNoEvents()
    {
        await using var sut = CreateSut();
        var events = Record(sut);
        var before = await CountAsync();

        var add = () => sut.Add(Feature(TooLong));

        var thrown = add.Should().Throw<GeoFeatureIdentifierException>().Which;
        thrown.Field.Should().Be("id");
        thrown.Length.Should().Be(GeoFeatureIdentifiers.MaxLength + 1);
        (await CountAsync()).Should().Be(before);
        (await NameAsync(TooLong)).Should().BeNull();
        (await NameAsync(TooLong[..GeoFeatureIdentifiers.MaxLength])).Should().BeNull("the id is not truncated into the column either");
        events.Should().BeEmpty();
    }

    [Fact]
    public async Task Add_AnAssetTypeIdOverTheMaximum_IsRefused_WithNothingWritten()
    {
        await using var sut = CreateSut();
        var events = Record(sut);
        var feature = Feature(NewId(), assetTypeId: TooLong);

        var add = () => sut.Add(feature);

        add.Should().Throw<GeoFeatureIdentifierException>().Which.Field.Should().Be("assetTypeId");
        (await NameAsync(feature.Id)).Should().BeNull();
        sut.GetById(feature.Id).Should().BeNull();
        events.Should().BeEmpty();
    }

    [Fact]
    public async Task Add_AnIdAndAssetTypeIdAtTheMaximum_AreWrittenAndReadBack()
    {
        await using var sut = CreateSut();
        var id = (_token + "-" + new string('m', GeoFeatureIdentifiers.MaxLength))[..GeoFeatureIdentifiers.MaxLength];
        var assetTypeId = new string('t', GeoFeatureIdentifiers.MaxLength);

        sut.Add(Feature(id, "at the maximum", assetTypeId));

        (await NameAsync(id)).Should().Be("at the maximum");
        var read = sut.GetById(id);
        read.Should().NotBeNull();
        read!.Id.Should().Be(id);
        read.Properties.AssetTypeId.Should().Be(assetTypeId);
    }

    [Fact]
    public async Task Update_WithAnAssetTypeIdOverTheMaximum_IsRefused_AndTheStoredVersionIsUnchanged()
    {
        await using var sut = CreateSut();
        var id = NewId();
        sut.Add(Feature(id, "stored"));
        var events = Record(sut);

        var update = () => sut.Update(Feature(id, "refused", TooLong));

        update.Should().Throw<GeoFeatureIdentifierException>().Which.Field.Should().Be("assetTypeId");
        (await NameAsync(id)).Should().Be("stored");
        (await AssetTypeIdAsync(id)).Should().Be("pole");
        sut.GetById(id)!.Properties.Name.Should().Be("stored");
        events.Should().BeEmpty();
    }

    [Fact]
    public async Task AddRange_WithOneBadFeatureAmongGoodOnes_IsRefusedWhole_WithNoneWritten()
    {
        await using var sut = CreateSut();
        var events = Record(sut);
        var good1 = Feature(NewId());
        var good2 = Feature(NewId());

        var addRange = () => sut.AddRange([good1, Feature(TooLong), good2]);

        addRange.Should().Throw<GeoFeatureIdentifierException>().Which.Field.Should().Be("id");
        (await NameAsync(good1.Id)).Should().BeNull();
        (await NameAsync(good2.Id)).Should().BeNull();
        (await CountAsync()).Should().Be(0);
        events.Should().BeEmpty();
    }

    [Fact]
    public async Task LoadAll_WithABadFeature_IsRefused_AndTheExistingRowsAreKept()
    {
        await using var sut = CreateSut();
        var kept1 = NewId();
        var kept2 = NewId();
        sut.AddRange([Feature(kept1, "kept 1"), Feature(kept2, "kept 2")]);
        var events = Record(sut);
        var replacement = Feature(NewId(), "replacement");

        var load = () => sut.LoadAll([replacement, Feature(NewId(), "bad", TooLong)]);

        load.Should().Throw<GeoFeatureIdentifierException>().Which.Field.Should().Be("assetTypeId");
        (await NameAsync(kept1)).Should().Be("kept 1");
        (await NameAsync(kept2)).Should().Be("kept 2");
        (await NameAsync(replacement.Id)).Should().BeNull();
        (await CountAsync()).Should().Be(2);
        sut.GetById(kept1).Should().NotBeNull();
        events.Should().BeEmpty();
    }

    [Fact]
    public async Task AfterARefusal_TheProviderStillWrites()
    {
        await using var sut = CreateSut();
        var refused = () => sut.Add(Feature(TooLong));
        refused.Should().Throw<GeoFeatureIdentifierException>();
        var id = NewId();

        sut.Add(Feature(id, "after the refusal"));

        (await NameAsync(id)).Should().Be("after the refusal");
    }

    private PostgresAssetProvider CreateSut()
    {
        var options = fixture.CreateOptions();
        return new(new GeoAssetsDbContext(options, new FakeTenantContext(_organization)), options,
            NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);
    }

    private static List<string> Record(PostgresAssetProvider sut)
    {
        var events = new List<string>();
        sut.FeatureAdded += (_, f) => events.Add("added " + f.Id);
        sut.FeatureUpdated += (_, f) => events.Add("updated " + f.Id);
        sut.FeatureDeleted += (_, id) => events.Add("deleted " + id);
        sut.CollectionChanged += (_, _) => events.Add("changed");
        return events;
    }

    private string NewId() => $"{_token}-{_next++}";

    private GeoFeature Feature(string id, string name = "feature", string assetTypeId = "pole") => new()
    {
        Id = id,
        Geometry = new GeoPoint(-38.5, -12.9),
        Properties = new GeoFeatureProperties
        {
            Name = name,
            AssetTypeId = assetTypeId,
            OrganizationId = _organization,
            CreatedAt = SeedTime,
            UpdatedAt = SeedTime,
        },
    };

    private async Task<long> CountAsync()
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        return await db.GeoEntities.IgnoreQueryFilters().LongCountAsync(r => r.OrganizationId == _organization);
    }

    private async Task<string?> NameAsync(string id)
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        return await db.GeoEntities.IgnoreQueryFilters().Where(r => r.Id == id).Select(r => r.Name).SingleOrDefaultAsync();
    }

    private async Task<string?> AssetTypeIdAsync(string id)
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        return await db.GeoEntities.IgnoreQueryFilters().Where(r => r.Id == id).Select(r => r.AssetTypeId).SingleOrDefaultAsync();
    }
}
