using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Targets;
using GeoAssets.Workflow.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>
/// XD01-609 on the real kernel host connecting as a role that is neither a superuser nor the tables' owner and has
/// <c>NOBYPASSRLS</c> (<see cref="NonOwnerRoleSiloHost"/>), through its own composition of the global target ledger (the
/// tenant-scoped <c>ServiceOrderDbContext</c>, <see cref="ITargetLedgerStore"/>, <see cref="TargetLedgerService"/>) over
/// the kernel's migrated chain: another organization's open exclusive hold is found and blocks, the owner of another
/// organization's ledger order is known, and a target id another organization's target holds is refused — as when the
/// host connects as the owner — while that organization's rows stay unreadable to the session. Every test uses ids of its
/// own on the collection's shared database.
/// </summary>
[Collection(NonOwnerRoleSiloHost.CollectionName)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class NonOwnerRoleTargetLedgerTests
{
    private static readonly OrderTargetPolicy Exclusive = new() { TargetAssetTypeIds = ["pole"], Exclusivity = OrderTargetExclusivity.BlockOnOverlap };

    private sealed record Case(Guid Holder, Guid Other, TargetLedgerOrder Held, TargetLedgerOrder Blocked, string FeatureId)
    {
        public static Case New()
        {
            var holder = Guid.NewGuid();
            var other = Guid.NewGuid();
            return new Case(
                holder,
                other,
                new TargetLedgerOrder("xd609-a", Guid.NewGuid().ToString(), "a-type", holder, Exclusive),
                new TargetLedgerOrder("xd609-b", Guid.NewGuid().ToString(), "b-type", other, Exclusive),
                $"xd609-{Guid.NewGuid():N}");
        }
    }

    private static ServiceOrderTarget Target(TargetLedgerOrder order, string featureId, string? id = null) =>
        new ServiceOrderTargetBuilder()
            .WithId(id ?? TargetLedger.TargetId(order.VerticalId, order.OrderId, featureId))
            .WithOrderId(order.OrderId)
            .WithFeatureId(featureId)
            .WithOrganizationId(order.OrganizationId)
            .Build() with { VerticalId = order.VerticalId };

    /// <summary>Runs <paramref name="work"/> in a scope of its own whose organization is <paramref name="organization"/>, as the ledger routes do.</summary>
    private static async Task<T> AsAsync<T>(NonOwnerRoleSiloHostContext host, Guid organization, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantOrganizationScope>().Enter(organization);
        return await work(scope.ServiceProvider);
    }

    private static async Task HoldAsync(NonOwnerRoleSiloHostContext host, Case c) =>
        (await AsAsync(host, c.Holder, sp => sp.GetRequiredService<ITargetLedgerStore>().ReserveAsync(c.Held, [Target(c.Held, c.FeatureId)], CancellationToken.None)))
            .Should().ContainSingle();

    [Fact]
    public async Task AnotherOrganizationsExclusiveHold_IsFoundAndBlocks_WithTheHolderRedacted()
    {
        var host = await NonOwnerRoleSiloHost.GetAsync();
        var c = Case.New();
        await HoldAsync(host, c);

        var usages = await AsAsync(host, c.Other, sp => sp.GetRequiredService<ITargetLedgerStore>().FindOpenUsagesAsync([c.FeatureId], c.Blocked.Key, CancellationToken.None));

        usages.Should().ContainSingle().Which.Should().Be(new TargetLedgerUsage(
            new OrderTargetUsage(c.FeatureId, c.Held.OrderId, c.Held.OrderTypeId, string.Empty, null, OrderTargetExclusivity.BlockOnOverlap, c.Held.VerticalId),
            c.Holder));
        OrderTargetSelectionService.LedgerConflicts(c.Blocked, [c.FeatureId], usages).Should()
            .Equal(new TargetLedgerConflict(c.FeatureId, c.Held.VerticalId, OrderTargetExclusivity.BlockOnOverlap, null, null));
    }

    [Fact]
    public async Task AnotherOrganizationsLedgerOrder_IsKnownAsTheirs()
    {
        var host = await NonOwnerRoleSiloHost.GetAsync();
        var c = Case.New();
        await HoldAsync(host, c);

        var owner = await AsAsync(host, c.Other, sp => sp.GetRequiredService<ITargetLedgerStore>().FindOrganizationAsync(c.Held.Key, CancellationToken.None));
        var belongsToAnother = await AsAsync(host, c.Other, sp => sp.GetRequiredService<TargetLedgerService>().BelongsToAnotherOrganizationAsync(c.Held.Key, c.Other, CancellationToken.None));

        owner.Should().Be(c.Holder);
        belongsToAnother.Should().BeTrue();
    }

    [Fact]
    public async Task ATargetWhoseIdAnotherOrganizationsTargetHolds_IsRefused_AndNothingIsWritten()
    {
        var host = await NonOwnerRoleSiloHost.GetAsync();
        var c = Case.New();
        await HoldAsync(host, c);
        var takenId = TargetLedger.TargetId(c.Held.VerticalId, c.Held.OrderId, c.FeatureId);

        var act = () => AsAsync(host, c.Other, sp => sp.GetRequiredService<ITargetLedgerStore>().ReserveAsync(c.Blocked, [Target(c.Blocked, "another-feature", takenId)], CancellationToken.None));

        (await act.Should().ThrowAsync<DbUpdateException>()).Which.Message.Should().Contain(takenId);
        (await CountAsOwnerAsync(host, c.Other)).Should().Be(0);
    }

    [Fact]
    public async Task TheHoldersRows_StayUnreadable_ToAnotherOrganizationsSession()
    {
        var host = await NonOwnerRoleSiloHost.GetAsync();
        var c = Case.New();
        await HoldAsync(host, c);

        (await CountAsAppRoleAsync(host, c.Other, c.Held.OrderId)).Should().Be(0);
        (await CountAsAppRoleAsync(host, c.Holder, c.Held.OrderId)).Should().Be(1, "the holder's own session reads its row");
    }

    private static async Task<long> CountAsAppRoleAsync(NonOwnerRoleSiloHostContext host, Guid organization, string orderId)
    {
        await using var connection = new NpgsqlConnection(host.AppConnectionString);
        await connection.OpenAsync();
        await using var count = new NpgsqlCommand(
            """
            SELECT set_config('app.current_organization_id', @org, false);
            SELECT count(*) FROM "ServiceOrderTargets" WHERE "ServiceOrderId" = @order;
            """,
            connection);
        count.Parameters.Add(new NpgsqlParameter("org", organization.ToString()));
        count.Parameters.Add(new NpgsqlParameter("order", orderId));
        await using var reader = await count.ExecuteReaderAsync();
        await reader.NextResultAsync();
        await reader.ReadAsync();
        return reader.GetInt64(0);
    }

    private static async Task<long> CountAsOwnerAsync(NonOwnerRoleSiloHostContext host, Guid organization)
    {
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync();
        await using var count = new NpgsqlCommand("""SELECT count(*) FROM "ServiceOrderTargets" WHERE "OrganizationId" = @org""", connection);
        count.Parameters.Add(new NpgsqlParameter("org", organization));
        return (long)(await count.ExecuteScalarAsync())!;
    }
}
