namespace GeoAssets.Server.Tests.SiloWrites;

/// <param name="Client">The started host's client.</param>
/// <param name="ConnectionString">The owner's connection string, for the tests' own checks.</param>
/// <param name="AppConnectionString">The connection string the host connects with: <see cref="NonOwnerRoleSiloHost.AppRole"/>'s.</param>
/// <param name="Services">The started host's services.</param>
internal sealed record NonOwnerRoleSiloHostContext(HttpClient Client, string ConnectionString, string AppConnectionString, IServiceProvider Services);
