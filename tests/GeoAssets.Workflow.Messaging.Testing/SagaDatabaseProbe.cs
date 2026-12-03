using GeoAssets.Core.Messaging;
using Npgsql;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>Reads a host's database directly — what its outbox, inbox and applied-batch store hold — for assertions.</summary>
public static class SagaDatabaseProbe
{
    /// <summary>The statuses of the outbox messages of <paramref name="messageType"/>, oldest first.</summary>
    public static async Task<IReadOnlyList<OutboxMessageStatus>> OutboxStatusesAsync(string connectionString, string messageType)
    {
        await using var connection = await OpenAsync(connectionString);
        await using var command = new NpgsqlCommand(
            """SELECT "Status" FROM "WorkflowOutboxMessages" WHERE "MessageType" = @type ORDER BY "CreatedAtUtc", "Id" """, connection);
        command.Parameters.AddWithValue("type", messageType);
        await using var reader = await command.ExecuteReaderAsync();
        var statuses = new List<OutboxMessageStatus>();
        while (await reader.ReadAsync()) statuses.Add((OutboxMessageStatus)reader.GetInt32(0));
        return statuses;
    }

    /// <summary>The ids of the outbox messages of <paramref name="messageType"/>, oldest first.</summary>
    public static async Task<IReadOnlyList<Guid>> OutboxIdsAsync(string connectionString, string messageType)
    {
        await using var connection = await OpenAsync(connectionString);
        await using var command = new NpgsqlCommand(
            """SELECT "Id" FROM "WorkflowOutboxMessages" WHERE "MessageType" = @type ORDER BY "CreatedAtUtc", "Id" """, connection);
        command.Parameters.AddWithValue("type", messageType);
        await using var reader = await command.ExecuteReaderAsync();
        var ids = new List<Guid>();
        while (await reader.ReadAsync()) ids.Add(reader.GetGuid(0));
        return ids;
    }

    /// <summary>How many messages <paramref name="consumerName"/> recorded as processed in the host's inbox.</summary>
    public static async Task<long> InboxRecordsAsync(string connectionString, string consumerName)
    {
        await using var connection = await OpenAsync(connectionString);
        await using var command = new NpgsqlCommand(
            """SELECT count(*) FROM "WorkflowInboxProcessedMessages" WHERE "ConsumerName" = @consumer""", connection);
        command.Parameters.AddWithValue("consumer", consumerName);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>How many asset mutation batches the kernel's catalog applied.</summary>
    public static async Task<long> AppliedBatchesAsync(string connectionString)
    {
        await using var connection = await OpenAsync(connectionString);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM applied_mutation_batches", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }
}
