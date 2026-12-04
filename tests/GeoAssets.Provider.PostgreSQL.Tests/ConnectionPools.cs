using Npgsql;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// Clears the Npgsql pools of the connection strings a test used, and only those (XD01-564): never every pool of the
/// process, which the test classes running in parallel with it hold too.
/// </summary>
internal static class ConnectionPools
{
    public static void Clear(params string[] connectionStrings)
    {
        ArgumentNullException.ThrowIfNull(connectionStrings);

        foreach (var connectionString in connectionStrings)
        {
            using var connection = new NpgsqlConnection(connectionString);
            NpgsqlConnection.ClearPool(connection);
        }
    }
}
