using FluentAssertions;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace GeoAssets.Workflow.EFCore.Tests;

/// <summary>
/// XD01-622: on PostgreSQL the <c>service_orders_row_version_touch</c> trigger gives a saved order a new RowVersion. A
/// caller that saves through <see cref="EFServiceOrderRepository.UpdateAsync"/> and re-reads the order on the same
/// repository (what the field-work transition endpoint answers its caller) must get that new RowVersion, or its next
/// write presents a stale one and is refused. SQLite fixtures can't show this: their RowVersion comes from an AFTER
/// UPDATE trigger EF never reads back.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class ServiceOrderRowVersionRoundTripTests : IAsyncLifetime
{
    private static readonly Guid Organization = Guid.Parse("62200000-0000-4000-8000-000000000622");

    private static readonly SemaphoreSlim StartLock = new(1, 1);
    private static string? _connectionString;
    private static DatabaseReset? _reset;

    public async Task InitializeAsync()
    {
        await EnsureDatabaseAsync();
        await _reset!.ResetAsync();
    }

    public Task DisposeAsync()
    {
        if (Volatile.Read(ref _connectionString) is { } connectionString)
        {
            using var connection = new NpgsqlConnection(connectionString);
            NpgsqlConnection.ClearPool(connection);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task AfterUpdate_ReReadingOnTheSameRepository_AnswersTheStoredRowVersion_AndASecondUpdateWithItSucceeds()
    {
        var connectionString = await EnsureDatabaseAsync();
        await using (var seed = new ServiceOrderDbContext(CreateOptions(connectionString)))
        {
            await new EFServiceOrderRepository(seed).AddAsync(NewOrder("order-622", ServiceOrderStatus.Pending));
        }

        await using var db = new ServiceOrderDbContext(CreateOptions(connectionString));
        var repository = new EFServiceOrderRepository(db);
        var read = (ServiceOrder)(await repository.GetByIdAsync("order-622"))!;

        await repository.UpdateAsync(WithStatus(read, ServiceOrderStatus.InProgress));
        var saved = (ServiceOrder)(await repository.GetByIdAsync("order-622"))!;

        saved.RowVersion.Should().Equal(await StoredRowVersionAsync(connectionString, "order-622"));
        saved.RowVersion.Should().NotEqual(read.RowVersion);

        await using var nextRequest = new ServiceOrderDbContext(CreateOptions(connectionString));
        var act = () => new EFServiceOrderRepository(nextRequest).UpdateAsync(WithStatus(saved, ServiceOrderStatus.OnHold));
        await act.Should().NotThrowAsync();
    }

    private static ServiceOrder NewOrder(string id, string status) => new()
    {
        Id = id,
        Title = id,
        OrderTypeId = "generic",
        CreatedBy = "xd01-622",
        Status = status,
        OrganizationId = Organization,
        CreatedAt = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc),
    };

    private static ServiceOrder WithStatus(ServiceOrder source, string status) => new()
    {
        Id = source.Id,
        Title = source.Title,
        OrderTypeId = source.OrderTypeId,
        CreatedBy = source.CreatedBy,
        Status = status,
        OrganizationId = source.OrganizationId,
        CreatedAt = source.CreatedAt,
        RowVersion = source.RowVersion,
    };

    private static async Task<byte[]> StoredRowVersionAsync(string connectionString, string id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""SELECT "RowVersion" FROM "ServiceOrders" WHERE "Id" = @id""", connection);
        command.Parameters.AddWithValue("id", id);
        return (byte[])(await command.ExecuteScalarAsync())!;
    }

    private static DbContextOptions<ServiceOrderDbContext> CreateOptions(string connectionString) =>
        new DbContextOptionsBuilder<ServiceOrderDbContext>().UseNpgsql(connectionString).Options;

    private static async Task<string> EnsureDatabaseAsync()
    {
        await StartLock.WaitAsync();
        try
        {
            if (_connectionString is not null) return _connectionString;

            var database = await ProcessDatabases.CreateAsync("service_order_row_version");
            await using (var db = new ServiceOrderDbContext(CreateOptions(database.ConnectionString)))
            {
                await db.Database.EnsureCreatedAsync();

                // The real chains' trigger (FieldService.Server's AddServiceOrderRowVersionTrigger, the same as the
                // kernel's history ends with); EnsureCreated builds the model only.
                await db.Database.ExecuteSqlRawAsync(
                    """
                    CREATE OR REPLACE FUNCTION touch_service_orders_row_version() RETURNS trigger AS $$
                    BEGIN
                        NEW."RowVersion" := uuid_send(gen_random_uuid());
                        RETURN NEW;
                    END;
                    $$ LANGUAGE plpgsql;

                    CREATE TRIGGER service_orders_row_version_touch
                    BEFORE INSERT OR UPDATE ON "ServiceOrders"
                    FOR EACH ROW EXECUTE FUNCTION touch_service_orders_row_version();
                    """);
            }

            _reset = await DatabaseReset.CreateAsync(database.ConnectionString);
            _connectionString = database.ConnectionString;
            return _connectionString;
        }
        finally
        {
            StartLock.Release();
        }
    }
}
