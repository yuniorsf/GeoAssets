using GeoAssets.Identity.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace GeoAssets.FieldService.Server.Tests;

internal static class KernelIdentitySyncTestHost
{
    /// <summary>
    /// The real FieldService host on <paramref name="fieldServiceConnectionString"/>, its identity sync feeds at
    /// <paramref name="kernel"/>, ServiceAuth's provider replaced by <paramref name="token"/> (none = ServiceAuth disabled),
    /// the sync workers polling every 200 ms when <paramref name="runSyncWorkers"/>.
    /// </summary>
    public static WebApplicationFactory<GeoCoreAssetQueryAdapter> Create(
        string fieldServiceConnectionString,
        KernelIdentitySyncStub kernel,
        IServiceAuthTokenProvider? token,
        CapturedLogs logs,
        bool runSyncWorkers) =>
        new WebApplicationFactory<GeoCoreAssetQueryAdapter>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Testing");
            host.UseSetting("ConnectionStrings:FieldService", fieldServiceConnectionString);
            host.UseSetting("OrganizationGrantSync:CoreApiBaseUrl", kernel.IdentityBaseUrl);
            host.UseSetting("OrganizationGrantSync:EnableSyncWorker", runSyncWorkers ? "true" : "false");
            host.UseSetting("OrganizationGrantSync:PollInterval", "00:00:00.200");
            host.ConfigureLogging(logging => logging.AddProvider(logs));
            host.ConfigureTestServices(services =>
            {
                services.RemoveAll<IServiceAuthTokenProvider>();
                if (token is not null) services.AddSingleton(token);
            });
        });
}
