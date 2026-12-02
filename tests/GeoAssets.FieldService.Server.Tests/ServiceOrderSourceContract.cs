using FluentAssertions;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.Workflow.Persistence.Contracts;

/// <summary>
/// What <c>"ServiceOrders"."SourceTenantDomain"</c> must do on PostgreSQL, whichever <see cref="ServiceOrderDbContext"/>
/// history built the database (ADR-003 D1, XD01-519): one body, compiled into the three suites that own a history — this
/// project (FieldService), GeoAssets.Security.Tests (the kernel) and GeoAssets.NeutralOperator.Server.Tests, which link it.
/// Everything goes through <see cref="EFServiceOrderRepository"/>, each step on a context of its own.
/// </summary>
internal static class ServiceOrderSourceContract
{
    private const string ColumnSql =
        """
        SELECT (data_type || ':' || character_maximum_length::text || ':' || is_nullable)::text AS "Value"
        FROM information_schema.columns
        WHERE table_schema = 'public' AND table_name = 'ServiceOrders' AND column_name = 'SourceTenantDomain'
        """;

    public static async Task AssertRoundTripsAndStaysFixedAsync(Func<ServiceOrderDbContext> newContext)
    {
        ArgumentNullException.ThrowIfNull(newContext);

        await using (var db = newContext())
        {
            (await db.Database.SqlQueryRaw<string>(ColumnSql).ToListAsync()).Should().Equal("character varying:253:YES");
        }

        var silo = $"src-silo-{Guid.NewGuid():N}"[..20];
        var kernel = $"src-kern-{Guid.NewGuid():N}"[..20];
        await AddAsync(newContext, Order(silo, "coelba.local"));
        await AddAsync(newContext, Order(kernel, sourceTenantDomain: null));

        (await ReadAsync(newContext, silo)).SourceTenantDomain.Should().Be("coelba.local");
        (await ReadAsync(newContext, kernel)).SourceTenantDomain.Should().BeNull("an order naming no source is on the kernel's features");

        // An update never changes the source, whatever it states: it is fixed when the order is created.
        var relabelled = (await ReadAsync(newContext, silo)).CopyWithSource("cemar.local");
        relabelled.Title = "Updated";
        await UpdateAsync(newContext, relabelled);
        var forgotten = (await ReadAsync(newContext, silo)).CopyWithSource(null);
        forgotten.Title = "Updated again";
        await UpdateAsync(newContext, forgotten);
        var claimed = (await ReadAsync(newContext, kernel)).CopyWithSource("coelba.local");
        await UpdateAsync(newContext, claimed);

        var stored = await ReadAsync(newContext, silo);
        stored.Title.Should().Be("Updated again");
        stored.SourceTenantDomain.Should().Be("coelba.local");
        (await ReadAsync(newContext, kernel)).SourceTenantDomain.Should().BeNull();
    }

    private static ServiceOrder Order(string id, string? sourceTenantDomain) => new()
    {
        Id = id,
        Title = "Created",
        CreatedBy = "tester",
        OrderTypeId = "inspection",
        CreatedAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
        SourceTenantDomain = sourceTenantDomain,
    };

    private static async Task AddAsync(Func<ServiceOrderDbContext> newContext, ServiceOrder order)
    {
        await using var db = newContext();
        await new EFServiceOrderRepository(db).AddAsync(order);
    }

    private static async Task<ServiceOrder> ReadAsync(Func<ServiceOrderDbContext> newContext, string id)
    {
        await using var db = newContext();
        var order = await new EFServiceOrderRepository(db).GetByIdAsync(id);
        return order.Should().BeOfType<ServiceOrder>().Subject;
    }

    private static async Task UpdateAsync(Func<ServiceOrderDbContext> newContext, ServiceOrder order)
    {
        await using var db = newContext();
        await new EFServiceOrderRepository(db).UpdateAsync(order);
    }
}
