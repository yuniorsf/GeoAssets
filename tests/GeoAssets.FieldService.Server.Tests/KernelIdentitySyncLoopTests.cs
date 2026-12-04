using System.Diagnostics;
using System.Net;
using FluentAssertions;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// XD01-560 end to end inside one process: the real FieldService host on a real database (its <see cref="ServiceOrderDbContext"/>
/// chain migrated on the shared PostGIS server, XD01-525), the chassis' <c>OrganizationGrantSyncWorker</c> and
/// <c>ScopedRoleAssignmentSyncWorker</c> polling every 200 ms against a WireMock.Net kernel that answers only the
/// <c>GeoAssets.ServiceCaller</c> token. With ServiceAuth's token both mirrors fill and every request carried it; with a token
/// the kernel refuses, the loops' 401s make <c>/readyz</c> 503 and nothing is mirrored.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class KernelIdentitySyncLoopTests : IAsyncLifetime, IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // SqlQueryRaw<string> maps a scalar result set through a column named "Value".
    private const string MirroredGrantsSql = """SELECT "GrantId"::text AS "Value" FROM "OrganizationGrantMirror" """;
    private const string MirroredScopedRolesSql = """SELECT "ExternalObjectId" AS "Value" FROM "ScopedRoleAssignmentMirror" """;

    private readonly KernelIdentitySyncStub _kernel = new();
    private readonly CapturedLogs _logs = new();
    private readonly TrackedDatabases _databases = new();
    private string _connectionString = "";
    private string _unpooledConnectionString = "";

    public async Task InitializeAsync()
    {
        var database = await _databases.CreateAsync("fieldservice_kernel_sync");
        _connectionString = database.ConnectionString;
        _unpooledConnectionString = database.UnpooledConnectionString;
        var options = new DbContextOptionsBuilder<ServiceOrderDbContext>()
            .UseNpgsql(_unpooledConnectionString, npgsql => npgsql.MigrationsAssembly("GeoAssets.FieldService.Server"))
            .Options;
        await using var db = new ServiceOrderDbContext(options);
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _databases.DisposeAsync();

    public void Dispose()
    {
        _kernel.Dispose();
        _logs.Dispose();
    }

    [Fact]
    public async Task TheSyncLoops_MirrorBothFeeds_AsTheServiceCaller()
    {
        using var host = Boot(new MutableServiceCallerToken(KernelIdentitySyncStub.ServiceCallerToken));

        await EventuallyAsync(async () =>
            (await QueryAsync(MirroredGrantsSql)).Count == 1 && (await QueryAsync(MirroredScopedRolesSql)).Count == 1);

        (await QueryAsync(MirroredGrantsSql)).Should().Equal(KernelIdentitySyncStub.Grant.GrantId.ToString());
        (await QueryAsync(MirroredScopedRolesSql)).Should().Equal(KernelIdentitySyncStub.ScopedRole.ExternalObjectId);

        _kernel.AuthorizationsTo(KernelIdentitySyncStub.GrantsPath).Should().NotBeEmpty()
            .And.OnlyContain(a => a == "Bearer " + KernelIdentitySyncStub.ServiceCallerToken);
        _kernel.AuthorizationsTo(KernelIdentitySyncStub.ScopedRolesPath).Should().NotBeEmpty()
            .And.OnlyContain(a => a == "Bearer " + KernelIdentitySyncStub.ServiceCallerToken);
        (await StatusAsync(host, "/readyz")).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TheSyncLoops_PersistentlyRefusedByTheKernel_MakeTheHostUnready()
    {
        using var host = Boot(new MutableServiceCallerToken("a-token-the-kernel-does-not-accept"));

        await EventuallyAsync(async () => await StatusAsync(host, "/readyz") == HttpStatusCode.ServiceUnavailable);

        (await StatusAsync(host, "/healthz")).Should().Be(HttpStatusCode.OK);
        _logs.Entries.Should().Contain(e => e.EventId == 5601);
        (await QueryAsync(MirroredGrantsSql)).Should().BeEmpty();
        (await QueryAsync(MirroredScopedRolesSql)).Should().BeEmpty();
    }

    private WebApplicationFactory<GeoCoreAssetQueryAdapter> Boot(MutableServiceCallerToken token)
    {
        var host = KernelIdentitySyncTestHost.Create(_connectionString, _kernel, token, _logs, runSyncWorkers: true);
        _ = host.Services;
        return host;
    }

    private static async Task<HttpStatusCode> StatusAsync(WebApplicationFactory<GeoCoreAssetQueryAdapter> host, string route)
    {
        using var http = host.CreateClient();
        using var response = await http.GetAsync(new Uri(route, UriKind.Relative));
        return response.StatusCode;
    }

    private async Task<List<string>> QueryAsync(string sql)
    {
        var options = new DbContextOptionsBuilder<ServiceOrderDbContext>().UseNpgsql(_unpooledConnectionString).Options;
        await using var db = new ServiceOrderDbContext(options);
        return await db.Database.SqlQueryRaw<string>(sql).ToListAsync();
    }

    private static async Task EventuallyAsync(Func<Task<bool>> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!await condition())
        {
            clock.Elapsed.Should().BeLessThan(Patience, "the sync loops poll every 200 ms");
            await Task.Delay(100);
        }
    }
}
