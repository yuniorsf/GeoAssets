using System.Data.Common;
using FluentAssertions;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace GeoAssets.IpBilling.EFCore.Tests;

/// <summary>
/// <see cref="EFMunicipioRepository.GetByIdsAsync"/> (XD01-683): the municípios of many ids in one read — the same number of
/// queries for one id as for many, never one per id — unknown ids absent, repeated ids answered once.
/// </summary>
public sealed class EFMunicipioRepositoryBatchReadTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly CommandCounter _commands = new();

    public EFMunicipioRepositoryBatchReadTests()
    {
        _connection.Open();
        using var schema = NewContext(counted: false);
        schema.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private IpBillingDbContext NewContext(bool counted = true)
    {
        var options = new DbContextOptionsBuilder<IpBillingDbContext>().UseSqlite(_connection);
        if (counted) options.AddInterceptors(_commands);
        return new IpBillingDbContext(options.Options);
    }

    private async Task<List<Municipio>> SeedAsync(int count)
    {
        await using var db = NewContext(counted: false);
        var repo = new EFMunicipioRepository(db);
        var seeded = Enumerable.Range(1, count)
            .Select(i => new Municipio
            {
                IbgeCode = $"35{i:D5}",
                Name = $"Município {i}",
                Uf = "SP",
                DistribuidoraOrganizationId = Guid.NewGuid(),
            })
            .ToList();
        foreach (var municipio in seeded) await repo.AddAsync(municipio);
        await repo.SaveChangesAsync();
        return seeded;
    }

    private async Task<(IReadOnlyList<Municipio> Found, int Commands)> ReadAsync(IReadOnlyCollection<Guid> ids)
    {
        await using var db = NewContext();
        var before = _commands.Count;
        var found = await new EFMunicipioRepository(db).GetByIdsAsync(ids);
        return (found, _commands.Count - before);
    }

    [Fact]
    public async Task GetByIdsAsync_ManyIds_ReadsThemWithAsManyQueriesAsOneId()
    {
        var seeded = await SeedAsync(6);

        var (one, oneCommands) = await ReadAsync([seeded[0].Id]);
        var (all, allCommands) = await ReadAsync([.. seeded.Select(m => m.Id)]);

        one.Should().ContainSingle().Which.Name.Should().Be("Município 1");
        all.Select(m => m.Name).Should().BeEquivalentTo(seeded.Select(m => m.Name));
        allCommands.Should().Be(oneCommands, "the municípios are read in one batch, never one query per id");
        allCommands.Should().BeLessThanOrEqualTo(2, "one read of the municípios and one of their grant-sync status");
    }

    [Fact]
    public async Task GetByIdsAsync_UnknownAndRepeatedIds_AnswersEachKnownMunicipioOnce()
    {
        var seeded = await SeedAsync(2);

        var (found, _) = await ReadAsync([seeded[0].Id, Guid.NewGuid(), seeded[0].Id, seeded[1].Id, Guid.Empty]);

        found.Select(m => m.Id).Should().BeEquivalentTo([seeded[0].Id, seeded[1].Id]);
        found.Single(m => m.Id == seeded[0].Id).Uf.Should().Be("SP");
    }

    [Fact]
    public async Task GetByIdsAsync_NoIds_AnswersNoneWithoutAQuery()
    {
        await SeedAsync(1);

        var (found, commands) = await ReadAsync([]);

        found.Should().BeEmpty();
        commands.Should().Be(0);
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecuting(command, eventData, result);
        }
    }
}
