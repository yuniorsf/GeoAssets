using FluentAssertions;
using GeoAssets.Core.Classification;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Provider.PostgreSQL.Tests.TestDoubles;
using Npgsql;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-502 — <see cref="PostgresAttributeClassificationQuery"/> against the collection's migrated PostGIS instance, each
/// test over a fresh asset type of its own (<see cref="ClassificationWorld"/>), the caller organization A:
/// <list type="bullet">
///   <item>unique values counted per value, ordered by count descending then value byte-wise, cut at the cap with
///   <c>truncated</c>, blank and missing values never counted, another asset type's values never counted;</item>
///   <item>equal intervals with the maximum in the last class, empty classes reported, one <c>min = max</c> range when
///   every value is the same;</item>
///   <item>quantiles at <c>i/N</c>, keeping N classes when breaks coincide;</item>
///   <item>the numeric grammar (whitespace trimmed, sign, decimals, exponents; <c>1e999</c>/<c>1e-301</c> out of range) and
///   <see cref="NonNumericAttributeException"/> for any value outside it;</item>
///   <item>no feature with the field → no classes; a read held past the client-side limit → <see cref="TimeoutException"/>.</item>
/// </list>
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class PostgresAttributeClassificationQueryTests(PostgresContainerFixture fixture)
{
    private const string Field = "status";
    private const string Height = "height";

    private PostgresAttributeClassificationQuery NewSut(Guid organization, TimeProvider? time = null) =>
        new(fixture.CreateOptions(), new FakeTenantContext(organization), time ?? TimeProvider.System);

    private static AttributeClassificationRequest Unique(int? maxCategories = null, string field = Field) =>
        new(field, AttributeClassificationMethod.UniqueValues, MaxCategories: maxCategories);

    private static AttributeClassificationRequest Equal(int? classes = null, string field = Height) =>
        new(field, AttributeClassificationMethod.EqualInterval, classes);

    private static AttributeClassificationRequest Quantiles(int? classes = null, string field = Height) =>
        new(field, AttributeClassificationMethod.Quantiles, classes);

    private Task<AttributeClassification> ClassifyAsync(ClassificationWorld world, AttributeClassificationRequest request) =>
        NewSut(world.OrgA).ClassifyAsync(world.AssetTypeId, request, CancellationToken.None);

    // ── UniqueValues ──────────────────────────────────────────────────────────

    [Fact]
    public async Task UniqueValues_AreCountedPerValue_ByCountDescending_ThenValueByteWise()
    {
        await using var world = new ClassificationWorld(fixture);
        await world
            .AddValues(world.OrgA, Field, "b", "b", "b", "a", "a", "a", "Z", "Z", "Z", "C", "C", "c", "é")
            .WriteAsync();

        var result = await ClassifyAsync(world, Unique());

        result.Classes.Should().Equal(
            AttributeClass.Category("Z", 3),
            AttributeClass.Category("a", 3),
            AttributeClass.Category("b", 3),
            AttributeClass.Category("C", 2),
            AttributeClass.Category("c", 1),
            AttributeClass.Category("é", 1));
        result.TotalCount.Should().Be(13);
        result.Truncated.Should().BeFalse();
        result.AssetTypeId.Should().Be(world.AssetTypeId);
        result.Field.Should().Be(Field);
        result.Method.Should().Be(AttributeClassificationMethod.UniqueValues);
    }

    [Fact]
    public async Task UniqueValues_BeyondTheCap_AreTruncated_TheTotalStillCountingEveryValue()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Field, "x", "x", "x", "y", "y", "z").WriteAsync();

        var result = await ClassifyAsync(world, Unique(maxCategories: 2));

        result.Classes.Should().Equal(AttributeClass.Category("x", 3), AttributeClass.Category("y", 2));
        result.Truncated.Should().BeTrue();
        result.TotalCount.Should().Be(6, "the truncated value's feature is still one with the attribute");
    }

    [Fact]
    public async Task UniqueValues_ExactlyAtTheCap_AreNotTruncated()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Field, "x", "y", "z").WriteAsync();

        var result = await ClassifyAsync(world, Unique(maxCategories: 3));

        result.Classes.Should().HaveCount(3);
        result.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task UniqueValues_WithoutACap_AnswerTheDefaultFifty_OfFiftyOne()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Field, [.. Enumerable.Range(0, 51).Select(i => $"v{i:D2}")]).WriteAsync();

        var result = await ClassifyAsync(world, Unique());

        result.Classes.Should().HaveCount(AttributeClassificationRequest.DefaultMaxCategories);
        result.Classes[0].Value.Should().Be("v00");
        result.Classes[^1].Value.Should().Be("v49");
        result.Truncated.Should().BeTrue();
        result.TotalCount.Should().Be(51);
    }

    [Fact]
    public async Task UniqueValues_NeverCountBlankOrMissingValues_NorAnotherAssetTypesOrField()
    {
        await using var world = new ClassificationWorld(fixture);
        await world
            .AddValues(world.OrgA, Field, "on", "", "   ")
            .Add(world.OrgA, ("other", "on"))
            .Add(world.OrgA)
            .Add(world.OrgA, ("Status", "on"))
            .AddOther(world.OrgA, (Field, "on"))
            .AddOther(world.OrgA, (Field, "off"))
            .WriteAsync();

        var result = await ClassifyAsync(world, Unique());

        result.Classes.Should().Equal(AttributeClass.Category("on", 1));
        result.TotalCount.Should().Be(1, "blank values, a missing key, a key differing in case and another type's features never count");
    }

    // Production defect (XD01-502): btrim(text) trims spaces only, so a tab/newline-only value counts as present and a
    // numeric value with a surrounding tab is refused as non-numeric — though NonNumericAttributeException documents
    // "surrounding whitespace ignored". Un-skip once the SQL trims every whitespace character.
    [Fact]
    public async Task ValuesOfOtherWhitespace_AreBlankOrTrimmed_LikeSpaces()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "1", "\t", "\n", "\t5\n").WriteAsync();

        var unique = await ClassifyAsync(world, Unique(field: Height));
        var ranges = await ClassifyAsync(world, Equal(classes: 2));

        unique.TotalCount.Should().Be(2);
        ranges.TotalCount.Should().Be(2);
        ranges.Classes[^1].Max.Should().Be(5);
    }

    [Fact]
    public async Task UniqueValues_OfAFieldNamedWithPunctuationAndSpaces_AreClassified()
    {
        const string field = "network.feeder-id:phase A";
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, field, "f1", "f1", "f2").WriteAsync();

        var result = await ClassifyAsync(world, Unique(field: field));

        result.Classes.Should().Equal(AttributeClass.Category("f1", 2), AttributeClass.Category("f2", 1));
    }

    [Fact]
    public async Task UniqueValues_KeepTheValueAsStored_NumbersIncluded()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Field, "10", "10", "9", "1e1").WriteAsync();

        var result = await ClassifyAsync(world, Unique());

        result.Classes.Should().Equal(
            AttributeClass.Category("10", 2), AttributeClass.Category("1e1", 1), AttributeClass.Category("9", 1));
    }

    // ── EqualInterval ─────────────────────────────────────────────────────────

    [Fact]
    public async Task EqualInterval_SplitsTheRangeEvenly_TheMaximumInTheLastClass()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "0", "1", "2.5", "5", "7.5", "10").WriteAsync();

        var result = await ClassifyAsync(world, Equal(classes: 4));

        result.Classes.Should().Equal(
            AttributeClass.Range(0, 2.5, 2),
            AttributeClass.Range(2.5, 5, 1),
            AttributeClass.Range(5, 7.5, 1),
            AttributeClass.Range(7.5, 10, 2));
        result.TotalCount.Should().Be(6);
        result.Truncated.Should().BeFalse();
        result.Method.Should().Be(AttributeClassificationMethod.EqualInterval);
    }

    [Fact]
    public async Task EqualInterval_ReportsEmptyClasses_AndDefaultsToFive()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "-10", "10", "10").WriteAsync();

        var result = await ClassifyAsync(world, Equal());

        result.Classes.Should().HaveCount(AttributeClassificationRequest.DefaultClasses);
        result.Classes.Select(c => c.Count).Should().Equal(1, 0, 0, 0, 2);
        result.Classes[0].Min.Should().Be(-10);
        result.Classes[^1].Max.Should().Be(10);
    }

    [Fact]
    public async Task EqualInterval_EveryValueTheSame_IsOneRange_HoldingThemAll()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "4", "4.0", " 4 ").WriteAsync();

        var result = await ClassifyAsync(world, Equal(classes: 5));

        result.Classes.Should().Equal(AttributeClass.Range(4, 4, 3));
        result.TotalCount.Should().Be(3);
    }

    [Fact]
    public async Task EqualInterval_ReadsTheNumericGrammar_TrimmingWhitespace()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, " 1 ", "-2", "1e2", "1.5E-3", "2.5e+1", "0", "9.9e299", "1e-300").WriteAsync();

        var result = await ClassifyAsync(world, Equal(classes: 2));

        result.TotalCount.Should().Be(8);
        result.Classes.Should().HaveCount(2);
        result.Classes[0].Min.Should().Be(-2);
        result.Classes[^1].Max.Should().Be(9.9e299);
        result.Classes.Sum(c => c.Count).Should().Be(8);
    }

    [Fact]
    public async Task EqualInterval_IgnoresBlankAndMissingValues_NotRefusingThem()
    {
        await using var world = new ClassificationWorld(fixture);
        await world
            .AddValues(world.OrgA, Height, "1", "3", "", "  ")
            .Add(world.OrgA, ("other", "x"))
            .AddOther(world.OrgA, (Height, "not a number"))
            .WriteAsync();

        var result = await ClassifyAsync(world, Equal(classes: 2));

        result.TotalCount.Should().Be(2);
        result.Classes.Should().Equal(AttributeClass.Range(1, 2, 1), AttributeClass.Range(2, 3, 1));
    }

    // ── Quantiles ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Quantiles_BreakAtEachQuarter_HoldingAboutTheSameCountEach()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "8", "7", "6", "5", "4", "3", "2", "1").WriteAsync();

        var result = await ClassifyAsync(world, Quantiles(classes: 4));

        result.Classes.Should().Equal(
            AttributeClass.Range(1, 2.75, 2),
            AttributeClass.Range(2.75, 4.5, 2),
            AttributeClass.Range(4.5, 6.25, 2),
            AttributeClass.Range(6.25, 8, 2));
        result.TotalCount.Should().Be(8);
        result.Method.Should().Be(AttributeClassificationMethod.Quantiles);
    }

    [Fact]
    public async Task Quantiles_WhoseBreaksCoincide_KeepEveryClass_TheZeroWidthOnesEmpty()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "1", "2", "2", "2", "2", "2", "2", "3").WriteAsync();

        var result = await ClassifyAsync(world, Quantiles(classes: 4));

        result.Classes.Should().Equal(
            AttributeClass.Range(1, 2, 1),
            AttributeClass.Range(2, 2, 0),
            AttributeClass.Range(2, 2, 0),
            AttributeClass.Range(2, 3, 7));
        result.Classes.Sum(c => c.Count).Should().Be(result.TotalCount);
    }

    [Fact]
    public async Task Quantiles_TwoClasses_BreakAtTheMedian()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "1", "2", "3", "10").WriteAsync();

        var result = await ClassifyAsync(world, Quantiles(classes: 2));

        result.Classes.Should().Equal(AttributeClass.Range(1, 2.5, 2), AttributeClass.Range(2.5, 10, 2));
    }

    [Fact]
    public async Task Quantiles_EveryValueTheSame_IsOneRange_HoldingThemAll()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "5", "5", "5").WriteAsync();

        var result = await ClassifyAsync(world, Quantiles());

        result.Classes.Should().Equal(AttributeClass.Range(5, 5, 3));
    }

    [Fact]
    public async Task Quantiles_WithoutClasses_DefaultToFive()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, [.. Enumerable.Range(1, 10).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))]).WriteAsync();

        var result = await ClassifyAsync(world, Quantiles());

        result.Classes.Should().HaveCount(AttributeClassificationRequest.DefaultClasses);
        result.Classes.Select(c => c.Count).Should().Equal(2, 2, 2, 2, 2);
    }

    // ── Values that are not numbers ───────────────────────────────────────────

    [Theory]
    [InlineData("abc")]
    [InlineData("1e999")]
    [InlineData("-1e999")]
    [InlineData("1e300")]
    [InlineData("1e-301")]
    [InlineData("+5")]
    [InlineData(".5")]
    [InlineData("5.")]
    [InlineData("1,5")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("0x10")]
    [InlineData("1e1000")]
    [InlineData("1 000")]
    public async Task ANumericMethod_OverAValueThatIsNotANumber_Throws_WithTheCounts(string value)
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "1", "2", value).WriteAsync();

        foreach (var request in new[] { Equal(), Quantiles() })
        {
            var act = () => ClassifyAsync(world, request);

            var thrown = (await act.Should().ThrowAsync<NonNumericAttributeException>()).Which;
            thrown.AssetTypeId.Should().Be(world.AssetTypeId);
            thrown.Field.Should().Be(Height);
            thrown.NonNumericCount.Should().Be(1);
            thrown.TotalCount.Should().Be(3);
        }
    }

    [Fact]
    public async Task ANumericMethod_CountsEveryValueThatIsNotANumber()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "1", "tall", "1e999", "short", "4").WriteAsync();

        var act = () => ClassifyAsync(world, Quantiles(classes: 3));

        var thrown = (await act.Should().ThrowAsync<NonNumericAttributeException>()).Which;
        thrown.NonNumericCount.Should().Be(3);
        thrown.TotalCount.Should().Be(5);
    }

    [Fact]
    public async Task UniqueValues_OverValuesThatAreNotNumbers_AreClassified()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "1e999", "tall").WriteAsync();

        var result = await ClassifyAsync(world, Unique(field: Height));

        result.Classes.Should().Equal(AttributeClass.Category("1e999", 1), AttributeClass.Category("tall", 1));
    }

    // ── Nothing to classify ───────────────────────────────────────────────────

    [Theory]
    [InlineData(AttributeClassificationMethod.UniqueValues)]
    [InlineData(AttributeClassificationMethod.EqualInterval)]
    [InlineData(AttributeClassificationMethod.Quantiles)]
    public async Task NoFeatureWithTheField_IsAClassificationWithNoClasses(AttributeClassificationMethod method)
    {
        await using var world = new ClassificationWorld(fixture);
        await world.Add(world.OrgA, ("other", "1")).AddValues(world.OrgA, Height, "", " ").WriteAsync();

        var result = await ClassifyAsync(world, new AttributeClassificationRequest(Height, method));

        result.TotalCount.Should().Be(0);
        result.Classes.Should().BeEmpty();
        result.Truncated.Should().BeFalse();
        result.Method.Should().Be(method);
    }

    [Fact]
    public async Task AnAssetTypeWithNoFeatures_IsAClassificationWithNoClasses()
    {
        var result = await NewSut(Guid.NewGuid()).ClassifyAsync(Guid.NewGuid().ToString(), Quantiles(), CancellationToken.None);

        result.TotalCount.Should().Be(0);
        result.Classes.Should().BeEmpty();
    }

    // ── Timeout ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task AReadHeldPastTheClientSideLimit_ThrowsTimeoutException()
    {
        await using var world = new ClassificationWorld(fixture);
        await world.AddValues(world.OrgA, Height, "1", "2").WriteAsync();
        var time = new ManualTimeProvider();

        await using var locker = new NpgsqlConnection(fixture.ConnectionString);
        await locker.OpenAsync();
        await using var lockTransaction = await locker.BeginTransactionAsync();
        await using (var lockCommand = new NpgsqlCommand("LOCK TABLE geo_entity IN ACCESS EXCLUSIVE MODE", locker, lockTransaction))
        {
            await lockCommand.ExecuteNonQueryAsync();
        }

        var classifying = NewSut(world.OrgA, time).ClassifyAsync(world.AssetTypeId, Equal(), CancellationToken.None);
        await WaitUntilAClassificationWaitsOnALockAsync();
        time.Created.Should().BeGreaterThan(0, "the read runs under a client-side timeout of the injected clock");

        time.FireAll();

        var thrown = (await FluentActions.Awaiting(() => classifying).Should().ThrowAsync<TimeoutException>()).Which;
        thrown.Message.Should().Contain("60 s");
        await lockTransaction.RollbackAsync();
    }

    private async Task WaitUntilAClassificationWaitsOnALockAsync()
    {
        await using var probe = new NpgsqlConnection(fixture.ConnectionString);
        await probe.OpenAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT count(*) FROM pg_stat_activity
                WHERE wait_event_type = 'Lock' AND query LIKE '%custom_attributes%' AND pid <> pg_backend_pid()
                """,
                probe);
            if ((long)(await command.ExecuteScalarAsync(deadline.Token))! > 0) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
        }
    }
}
