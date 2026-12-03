using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Identity;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Projects;
using GeoAssets.Projects.Persistence;
using GeoAssets.Testing.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Server.Tests;

/// <summary>
/// XD01-539 — kernel replicas starting together each run <see cref="DefaultProjectSeeder.SeedDefaultProjectsAsync"/> over
/// one database: every run succeeds and every organization ends with exactly one General Project.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class DefaultProjectSeederConcurrencyTests
{
    private const int Runs = 4;
    private const int Organizations = 5;

    /// <summary>A database migrated to the head of the kernel's identity and Project chains.</summary>
    private static readonly DatabaseTemplate IdentityAndProjectsSchema = new("server-identity-projects", async connectionString =>
    {
        await using (var identity = new GeoIdentityDbContext(ServerMigrationsOptions<GeoIdentityDbContext>(connectionString)))
            await identity.Database.MigrateAsync();

        await using (var projects = new ProjectDbContext(ServerMigrationsOptions<ProjectDbContext>(connectionString)))
            await projects.Database.MigrateAsync();
    }, typeof(GeoIdentityDbContext), typeof(ProjectDbContext), typeof(HttpTenantContext));

    [Fact]
    public async Task SeedDefaultProjectsAsync_ConcurrentRunsOnOneDatabase_AllSucceedAndSeedOneGeneralProjectPerOrganization()
    {
        var server = await SharedPostgis.GetServerAsync();
        await using var database = await server.CreateDatabaseAsync("default_projects_race", IdentityAndProjectsSchema);
        var organizationIds = await SeedOrganizationsAsync(database.UnpooledConnectionString);
        var hosts = Enumerable.Range(0, Runs).Select(_ => Services(database.UnpooledConnectionString)).ToList();
        try
        {
            foreach (var host in hosts) await WarmUpAsync(host);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task<string?> RunAsync(ServiceProvider host)
            {
                await start.Task;
                try
                {
                    await host.SeedDefaultProjectsAsync();
                    return null;
                }
                catch (Exception e)
                {
                    return e.ToString();
                }
            }

            var runs = hosts.Select(host => Task.Run(() => RunAsync(host))).ToList();
            start.SetResult();
            var failures = (await Task.WhenAll(runs)).OfType<string>().ToList();

            failures.Should().BeEmpty();
            await using var scope = hosts[0].CreateAsyncScope();
            var general = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetAllAsync())
                .Where(p => p.Kind == ProjectKind.General)
                .GroupBy(p => p.OrganizationId)
                .Select(g => new { OrganizationId = g.Key, Count = g.Count() })
                .ToList();
            general.Should().BeEquivalentTo(organizationIds.Select(id => new { OrganizationId = id, Count = 1 }));
        }
        finally
        {
            foreach (var host in hosts) await host.DisposeAsync();
        }
    }

    private static async Task<IReadOnlyList<Guid>> SeedOrganizationsAsync(string connectionString)
    {
        await using var db = new GeoIdentityDbContext(ServerMigrationsOptions<GeoIdentityDbContext>(connectionString));
        await GeoIdentitySeeder.SeedAsync(db, new FakeTimeProvider());
        for (var i = 1; i < Organizations; i++)
        {
            db.Organizations.Add(new Organization
            {
                Id = Guid.NewGuid(),
                Name = $"Organization {i}",
                Slug = $"organization-{i}",
                IsActive = true,
                CreatedAt = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc),
            });
        }

        await db.SaveChangesAsync();
        return await db.Organizations.Select(o => o.Id).ToListAsync();
    }

    /// <summary>Builds each host's contexts' models and reads once, so the runs start together at their first seeding query.</summary>
    private static async Task WarmUpAsync(ServiceProvider host)
    {
        await using var scope = host.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<GeoIdentityDbContext>().Organizations.CountAsync();
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetAllAsync();
    }

    private static ServiceProvider Services(string connectionString) =>
        new ServiceCollection()
            .AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero)))
            .AddGeoIdentity(o => o.UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly("GeoAssets.Server")))
            .AddProjectPersistence(o => o.UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly("GeoAssets.Server")))
            .BuildServiceProvider();

    private static DbContextOptions<TContext> ServerMigrationsOptions<TContext>(string connectionString)
        where TContext : DbContext =>
        new DbContextOptionsBuilder<TContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly("GeoAssets.Server"))
            .Options;
}
