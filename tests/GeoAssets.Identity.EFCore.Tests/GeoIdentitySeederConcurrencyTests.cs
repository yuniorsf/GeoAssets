using FluentAssertions;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Identity.Authorization.Modules;
using GeoAssets.Testing.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Identity.EFCore.Tests;

/// <summary>
/// XD01-539 — kernel replicas (and vertical replicas registering their permissions) seed one identity database at once:
/// <see cref="GeoIdentitySeeder.SeedAsync(GeoIdentityDbContext, TimeProvider, IEnumerable{IModulePermissionContributor}, CancellationToken)"/>
/// and <see cref="GeoIdentitySeeder.ApplyModulePermissionsAsync"/> started together on one PostgreSQL database every one
/// succeed, and the rows are there once — as many as one run alone seeds.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class GeoIdentitySeederConcurrencyTests
{
    private const int Runs = 4;

    private static readonly Guid WidgetEditorRoleId = new("10000000-0000-0000-0000-0000000005a9");

    private sealed class TestContributor(
        string verticalId, IEnumerable<PermissionDefinition> permissions, IEnumerable<RoleBundleContribution> roleBundles)
        : IModulePermissionContributor
    {
        public string VerticalId { get; } = verticalId;
        public IEnumerable<PermissionDefinition> Permissions { get; } = permissions;
        public IEnumerable<RoleBundleContribution> RoleBundles { get; } = roleBundles;
    }

    private static readonly PermissionDefinition[] WidgetPermissions =
    [
        new("widgets:read", "widgets", "read", "permissions.widgets.read"),
        new("widgets:edit", "widgets", "edit", "permissions.widgets.edit"),
    ];

    private static readonly RoleBundleContribution[] WidgetBundles =
    [
        new(WidgetEditorRoleId, "WidgetEditor", "Edita widgets", ["widgets:read", "widgets:edit", "serviceorders:read"]),
    ];

    private static TestContributor Widgets() => new("widgets", WidgetPermissions, WidgetBundles);

    private static ModulePermissionSet WidgetSet() =>
        new() { Permissions = [.. WidgetPermissions], RoleBundles = [.. WidgetBundles] };

    [Fact]
    public async Task SeedAsync_ConcurrentRunsOnOneEmptyDatabase_AllSucceedAndSeedEveryRowOnce()
    {
        var server = await SharedPostgis.GetServerAsync();
        await using var expected = await server.CreateDatabaseAsync("identity_seed_once");
        await using var database = await server.CreateDatabaseAsync("identity_seed_race");
        await CreateSchemaAsync(expected.UnpooledConnectionString);
        await CreateSchemaAsync(database.UnpooledConnectionString);
        await using (var once = NewContext(expected.UnpooledConnectionString))
            await GeoIdentitySeeder.SeedAsync(once, new FakeTimeProvider(), [Widgets()]);

        var failures = await RunConcurrentlyAsync(database.UnpooledConnectionString,
            db => GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider(), [Widgets()]));

        failures.Should().BeEmpty();
        var counts = await CountsAsync(database.UnpooledConnectionString);
        counts.Should().Be(await CountsAsync(expected.UnpooledConnectionString));
        counts.Organizations.Should().Be(1);
        counts.Policies.Should().Be(5);
    }

    [Fact]
    public async Task ApplyModulePermissionsAsync_ConcurrentRunsOfOneSet_AllSucceedAndAddItOnce()
    {
        var server = await SharedPostgis.GetServerAsync();
        await using var database = await server.CreateDatabaseAsync("identity_apply_race");
        await CreateSchemaAsync(database.UnpooledConnectionString);
        await using (var seed = NewContext(database.UnpooledConnectionString))
            await GeoIdentitySeeder.SeedAsync(seed, new FakeTimeProvider());
        var before = await CountsAsync(database.UnpooledConnectionString);
        var changed = new bool[Runs];
        var run = -1;

        var failures = await RunConcurrentlyAsync(database.UnpooledConnectionString, async db =>
        {
            var index = Interlocked.Increment(ref run);
            changed[index] = await GeoIdentitySeeder.ApplyModulePermissionsAsync(db, WidgetSet());
        });

        failures.Should().BeEmpty();
        changed.Count(c => c).Should().Be(1, "exactly one run finds the set missing; the others find it applied");
        var after = await CountsAsync(database.UnpooledConnectionString);
        after.Should().Be(before with
        {
            Permissions = before.Permissions + WidgetPermissions.Length,
            Roles = before.Roles + 1,
            RolePermissions = before.RolePermissions + 3,
        });
    }

    /// <summary>
    /// Runs <paramref name="seed"/> <see cref="Runs"/> times at once, each over a context of its own whose connection is
    /// open before any starts — so they all start together — and answers every run's failure.
    /// </summary>
    private static async Task<IReadOnlyList<string>> RunConcurrentlyAsync(string connectionString, Func<GeoIdentityDbContext, Task> seed)
    {
        var ready = 0;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<string?> RunAsync()
        {
            try
            {
                await using var db = NewContext(connectionString);
                await db.Database.OpenConnectionAsync();
                if (Interlocked.Increment(ref ready) == Runs) start.TrySetResult();
                await start.Task;
                await seed(db);
                return null;
            }
            catch (Exception e)
            {
                if (Interlocked.Increment(ref ready) == Runs) start.TrySetResult();
                return e.ToString();
            }
        }

        var outcomes = await Task.WhenAll(Enumerable.Range(0, Runs).Select(_ => Task.Run(RunAsync)));
        return [.. outcomes.OfType<string>()];
    }

    private static async Task CreateSchemaAsync(string connectionString)
    {
        await using var db = NewContext(connectionString);
        await db.Database.EnsureCreatedAsync();
    }

    private static async Task<SeededCounts> CountsAsync(string connectionString)
    {
        await using var db = NewContext(connectionString);
        return new SeededCounts(
            await db.Organizations.CountAsync(),
            await db.Permissions.CountAsync(),
            await db.Roles.CountAsync(),
            await db.RolePermissions.CountAsync(),
            await db.Policies.CountAsync(),
            await db.PolicyRequirements.CountAsync());
    }

    private static GeoIdentityDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<GeoIdentityDbContext>().UseNpgsql(connectionString).Options);

    private sealed record SeededCounts(int Organizations, int Permissions, int Roles, int RolePermissions, int Policies, int PolicyRequirements);
}
