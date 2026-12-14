using System.Data.Common;
using FluentAssertions;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Identity.Authorization.EFCore.Repositories;
using GeoAssets.Identity.Authorization.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Identity.EFCore.Tests;

/// <summary>
/// XD01-682: <see cref="EFUserRepository.GetByIdsAsync"/> and <see cref="EFOrganizationRepository.GetByIdsAsync"/> read every
/// requested row in one query — never one per id — leave unknown ids out, and answer an empty input without a query.
/// </summary>
public sealed class EFRepositoryGetByIdsTests : IAsyncLifetime, IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Unknown = new("e0e0e0e0-0000-4000-8000-000000000682");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FakeTimeProvider _time = new(Now);
    private readonly CommandCounter _commands = new();

    private readonly List<AppUser> _users = [];
    private readonly List<Organization> _organizations = [];

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using var db = NewContext();
        await db.Database.EnsureCreatedAsync();

        for (var i = 0; i < 5; i++)
            _organizations.Add(new Organization { Name = $"Org {i}", Slug = $"org-{i}", CreatedAt = Now.UtcDateTime });
        for (var i = 0; i < 12; i++)
            _users.Add(new AppUser
            {
                ExternalObjectId = $"oid-{i}",
                Email = $"user{i}@example.com",
                DisplayName = $"User {i}",
                OrganizationId = _organizations[i % _organizations.Count].Id,
                CreatedAt = Now.UtcDateTime,
            });

        db.AddRange(_organizations);
        db.AddRange(_users);
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose() => _connection.Dispose();

    private GeoIdentityDbContext NewContext(bool counted = false)
    {
        var options = new DbContextOptionsBuilder<GeoIdentityDbContext>().UseSqlite(_connection);
        if (counted) options.AddInterceptors(_commands);
        return new GeoIdentityDbContext(options.Options);
    }

    [Fact]
    public async Task Users_ManyIds_AreReadInOneQuery()
    {
        await using var db = NewContext(counted: true);
        var wanted = _users.Take(10).Select(u => u.Id).ToList();

        var users = await new EFUserRepository(db, _time).GetByIdsAsync(wanted);

        users.Select(u => u.Id).Should().BeEquivalentTo(wanted);
        users.Should().OnlyContain(u => u.DisplayName.StartsWith("User ", StringComparison.Ordinal));
        _commands.Count.Should().Be(1);
    }

    [Fact]
    public async Task Users_DuplicatesAndUnknownIds_AnswerEachKnownUserOnce()
    {
        await using var db = NewContext();
        var (first, second) = (_users[0].Id, _users[1].Id);

        var users = await new EFUserRepository(db, _time).GetByIdsAsync([first, second, first, Unknown]);

        users.Select(u => u.Id).Should().BeEquivalentTo([first, second]);
    }

    [Fact]
    public async Task Users_EmptyIds_AnswerEmptyWithoutAQuery()
    {
        await using var db = NewContext(counted: true);

        var users = await new EFUserRepository(db, _time).GetByIdsAsync([]);

        users.Should().BeEmpty();
        _commands.Count.Should().Be(0);
    }

    [Fact]
    public async Task Organizations_ManyIds_AreReadInOneQuery()
    {
        await using var db = NewContext(counted: true);
        var wanted = _organizations.Select(o => o.Id).Append(Unknown).Append(_organizations[0].Id).ToList();

        var organizations = await new EFOrganizationRepository(db).GetByIdsAsync(wanted);

        organizations.Select(o => o.Id).Should().BeEquivalentTo(_organizations.Select(o => o.Id));
        organizations.Single(o => o.Id == _organizations[2].Id).Name.Should().Be("Org 2");
        _commands.Count.Should().Be(1);
    }

    [Fact]
    public async Task Organizations_EmptyIds_AnswerEmptyWithoutAQuery()
    {
        await using var db = NewContext(counted: true);

        var organizations = await new EFOrganizationRepository(db).GetByIdsAsync([]);

        organizations.Should().BeEmpty();
        _commands.Count.Should().Be(0);
    }

    [Fact]
    public async Task UsersByEmail_ManyEmails_AreReadInOneQuery_AsGetByEmailAsyncMatchesThem()
    {
        await using var db = NewContext(counted: true);
        var wanted = _users.Take(8).Select(u => u.Email).Append("nobody@example.com").Append(_users[0].Email).ToList();

        var users = await new EFUserRepository(db, _time).GetByEmailsAsync(wanted);

        users.Select(u => u.Id).Should().BeEquivalentTo(_users.Take(8).Select(u => u.Id));
        _commands.Count.Should().Be(1);
    }

    [Fact]
    public async Task UsersByEmail_MatchTheWayGetByEmailAsyncDoes()
    {
        await using var singleDb = NewContext();
        var repository = new EFUserRepository(singleDb, _time);
        var probe = _users[3].Email.ToUpperInvariant();
        var single = await repository.GetByEmailAsync(probe);

        await using var db = NewContext();
        var batch = await new EFUserRepository(db, _time).GetByEmailsAsync([probe]);

        batch.Select(u => u.Id).Should().BeEquivalentTo(single is null ? [] : new[] { single.Id });
    }

    [Fact]
    public async Task UsersByEmail_EmptyEmails_AnswerEmptyWithoutAQuery()
    {
        await using var db = NewContext(counted: true);

        var users = await new EFUserRepository(db, _time).GetByEmailsAsync([]);

        users.Should().BeEmpty();
        _commands.Count.Should().Be(0);
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => _count;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecuting(command, eventData, result);
        }
    }
}
