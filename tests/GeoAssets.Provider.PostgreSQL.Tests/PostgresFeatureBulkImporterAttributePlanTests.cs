using System.Data.Common;
using System.Security.Cryptography;
using FluentAssertions;
using GeoAssets.Core.FeatureImport;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Entities;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-628: an import chunk replaces its updated features' <c>geo_entity_attribute</c> rows through the primary key's
/// index, even when the table's statistics put <c>"EntityId"</c>'s distinct count far too low (which made the planner read
/// the whole table for every chunk of a 12-million-feature import), and a chunk of new features deletes nothing at all.
/// The plans are read from <c>auto_explain</c>, sent to the importer's own connections as notices.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class PostgresFeatureBulkImporterAttributePlanTests(PostgresContainerFixture fixture) : IAsyncLifetime
{
    private const string AttributeDelete = "DELETE FROM geo_entity_attribute";

    private readonly Guid _organization = Guid.NewGuid();
    private readonly Guid _assetType = Guid.NewGuid();
    private readonly List<string> _featureIds = [];
    private readonly ExplainingConnections _explained = new();
    private readonly double _lon = RandomNumberGenerator.GetInt32(-170, 170) + 0.5;
    private readonly double _lat = RandomNumberGenerator.GetInt32(-60, 60) + 0.5;

    public async Task InitializeAsync()
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        db.Set<AssetTypeRow>().Add(new AssetTypeRow
        {
            Id = _assetType,
            Name = "attribute-plan " + _assetType.ToString("N"),
            AllowedGeometryType = GeometryType.Point,
            OrganizationId = _organization,
        });
        await db.SaveChangesAsync();
        await UnderestimateEntityIdDistinctCountAsync(reset: false);
    }

    public async Task DisposeAsync()
    {
        await UnderestimateEntityIdDistinctCountAsync(reset: true);
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        await db.GeoEntities.IgnoreQueryFilters().Where(e => _featureIds.Contains(e.Id)).ExecuteDeleteAsync();
        await db.Set<AssetTypeRow>().Where(t => t.Id == _assetType).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task AChunkUpdatingFeatures_DeletesTheirAttributeRowsThroughThePrimaryKey_WhateverTheStatisticsSay()
    {
        var features = Enumerable.Range(0, 20).Select(i => Feature(NewId(), i, "before")).ToList();
        await ImportAsync(features);

        var result = await ImportAsync([.. features.Select(f => Feature(f.Id, 0, "after"))]);

        result.Updated.Should().Be(20);
        var plan = _explained.PlanOf(AttributeDelete);
        plan.Should().NotBeNull("the updated features' old attribute rows are deleted");
        plan.Should().Contain("PK_geo_entity_attribute").And.NotContain("Seq Scan");
        (await AttributeValuesAsync(features[0].Id)).Should().Equal("after");
    }

    [Fact]
    public async Task AChunkOfNewFeatures_DeletesNoAttributeRows()
    {
        var id = NewId();

        var result = await ImportAsync([Feature(id, 0, "new")]);

        result.Inserted.Should().Be(1);
        _explained.PlanOf(AttributeDelete).Should().BeNull("a feature that did not exist has no attribute rows to delete");
        (await AttributeValuesAsync(id)).Should().Equal("new");
    }

    [Fact]
    public async Task AChunkMixingNewAndUpdatedFeatures_ReplacesOnlyTheUpdatedOnesRows_AndWritesBoth()
    {
        var existing = NewId();
        await ImportAsync([Feature(existing, 0, "before")]);
        var added = NewId();

        var result = await ImportAsync([Feature(existing, 0, "after"), Feature(added, 1, "added")]);

        result.Inserted.Should().Be(1);
        result.Updated.Should().Be(1);
        (await AttributeValuesAsync(existing)).Should().Equal("after");
        (await AttributeValuesAsync(added)).Should().Equal("added");
    }

    private Task<FeatureImportChunkResult> ImportAsync(IReadOnlyList<GeoFeature> features)
    {
        _explained.Clear();
        var options = new DbContextOptionsBuilder<GeoAssetsDbContext>(fixture.CreateOptions()).AddInterceptors(_explained).Options;
        var importer = new PostgresFeatureBulkImporter(options, TimeProvider.System);
        return importer.ImportChunkAsync(new FeatureImportChunkRequest(_organization, "import-1", "plan/scope", features), CancellationToken.None);
    }

    /// <summary>
    /// <c>n_distinct = 1</c> makes the planner expect every row to match any id, as the sampled statistics of a huge table
    /// nearly did (98,325 distinct entities against 9.6 million).
    /// </summary>
    private async Task UnderestimateEntityIdDistinctCountAsync(bool reset)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        var option = reset ? "RESET (n_distinct)" : "SET (n_distinct = 1)";
        await using var command = new NpgsqlCommand(
            $"""ALTER TABLE geo_entity_attribute ALTER COLUMN "EntityId" {option}; ANALYZE geo_entity_attribute""", connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<IReadOnlyList<string>> AttributeValuesAsync(string id)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """SELECT "Value" FROM geo_entity_attribute WHERE "EntityId" = @id AND "Key" = 'plate'""", connection);
        command.Parameters.AddWithValue("id", id);
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            values.Add(reader.GetString(0));
        return values;
    }

    private string NewId()
    {
        var id = $"plan-{Guid.NewGuid():N}"[..30];
        _featureIds.Add(id);
        return id;
    }

    private GeoFeature Feature(string id, int offset, string plate) => new()
    {
        Id = id,
        Geometry = new GeoPoint(_lon + (offset * 0.001), _lat + (offset * 0.001)),
        Properties = new GeoFeatureProperties
        {
            Name = id,
            AssetTypeId = _assetType.ToString(),
            OrganizationId = _organization,
            CustomAttributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["plate"] = plate },
        },
    };

    /// <summary>
    /// Loads <c>auto_explain</c> on every connection the importer opens and has it send each statement's plan back as a
    /// notice, kept by the statement's text.
    /// </summary>
    private sealed class ExplainingConnections : DbConnectionInterceptor
    {
        private readonly List<string> _plans = [];

        public string? PlanOf(string statement)
        {
            lock (_plans)
                return _plans.FirstOrDefault(plan => plan.Contains(statement, StringComparison.Ordinal));
        }

        public void Clear()
        {
            lock (_plans)
                _plans.Clear();
        }

        public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            var npgsql = (NpgsqlConnection)connection;
            npgsql.Notice += (_, args) =>
            {
                lock (_plans)
                    _plans.Add(args.Notice.MessageText);
            };
            await using var command = new NpgsqlCommand(
                """
                LOAD 'auto_explain';
                SET auto_explain.log_min_duration = 0;
                SET client_min_messages = log;
                """, npgsql);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
