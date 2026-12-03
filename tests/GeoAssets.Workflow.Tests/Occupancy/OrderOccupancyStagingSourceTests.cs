using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.NeutralOperator.Application;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Targets;
using GeoAssets.Workflow.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static GeoAssets.Workflow.Tests.Occupancy.OccupancyStagingFixture;

namespace GeoAssets.Workflow.Tests.Occupancy;

/// <summary>
/// XD01-566: whether a target is a pole is read from the catalog of its order's source — the kernel's for a kernel order, the
/// silo's for a silo order (<see cref="ServiceOrder.SourceTenantDomain"/>) — through <see cref="ISourceAssetTypeReader"/>; the
/// deprecated <see cref="OrderOccupancyOptions.PoleAssetTypeIds"/> still make a pole without any read; an unavailable catalog is
/// reported as such, never as "not a pole".
/// </summary>
public sealed class OrderOccupancyStagingSourceTests
{
    private const string Silo = "cemar.local";

    private static readonly AssetType SupportType = new() { Id = new Guid("00000000-0000-0000-0000-000000000004"), Name = "Poste", Roles = ["occupiable-support"] };
    private static readonly AssetType PlainType = new() { Id = new Guid("00000000-0000-0000-0000-000000000001"), Name = "Transformador" };

    private static OccupancyStagingFixture Fixture()
    {
        var fixture = new OccupancyStagingFixture();
        fixture.Options.PoleAssetTypeIds.Clear();
        return fixture;
    }

    private static OrderOccupancyStagingService Sut(OccupancyStagingFixture f, ISourceAssetTypeReader? reader) =>
        new(f.Orders, f.OrderTypes, f.Rules, f.Targets, f.Occupancy, f.ChangeSets, f.ChangeSets, f.Options, f.Clock, reader);

    /// <summary>An order of organization A on <paramref name="source"/>'s features with one target of <paramref name="assetTypeId"/>.</summary>
    private static async Task SeedAsync(OccupancyStagingFixture f, string? source, string assetTypeId, string orderId = OrderId)
    {
        await f.Orders.AddAsync(new ServiceOrder
        {
            Id = orderId,
            Title = orderId,
            OrderTypeId = OccupancyStagingFixture.OrderTypeId,
            Status = ServiceOrderStatus.Draft,
            CreatedBy = "creator-1",
            OrganizationId = OrgA,
            SourceTenantDomain = source,
            CreatedAt = Now.UtcDateTime.AddDays(-1),
        });
        await f.Targets.AddRangeAsync(
            orderId,
            [new ServiceOrderTargetBuilder().WithId(TargetId(orderId: orderId)).WithOrderId(orderId).WithFeatureId(Pole)
                .WithAssetTypeId(assetTypeId).WithOrganizationId(OrgA).Build()],
            CancellationToken.None);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Silo)]
    public async Task ATargetIsAPole_ByTheRolesOfItsOrdersSourceCatalog_ReadFromThatSourceOnly(string? source)
    {
        var f = Fixture();
        var reader = new BySourceReader { [source ?? ""] = [PlainType, SupportType], [source is null ? Silo : ""] = [PlainType] };
        await SeedAsync(f, source, SupportType.Id.ToString());

        var view = await Sut(f, reader).GetAsync(OrderId, TargetId(), Admin, CancellationToken.None);

        view.PoleFeatureId.Should().Be(Pole);
        reader.Reads.Should().Equal([source]);
    }

    [Fact]
    public async Task AType_ThatIsAPoleOnlyInTheKernel_IsNotAPole_OnASiloOrder()
    {
        var f = Fixture();
        var reader = new BySourceReader { [""] = [SupportType], [Silo] = [] };
        await SeedAsync(f, Silo, SupportType.Id.ToString());

        var act = () => Sut(f, reader).StageAsync(OrderId, TargetId(), [OccupancyChangeBuilder.Add(slotIndex: 4)], Admin, CancellationToken.None);

        (await act.Should().ThrowAsync<TargetIsNotAPoleException>()).Which.AssetTypeId.Should().Be(SupportType.Id.ToString());
        reader.Reads.Should().Equal(Silo);
        f.ChangeSets.Snapshot().Should().BeEmpty();
    }

    [Fact]
    public async Task EveryTargetMember_ReadsTheOrdersSource_ForStagingAndDiscardingToo()
    {
        var f = Fixture();
        var reader = new BySourceReader { [Silo] = [SupportType] };
        await SeedAsync(f, Silo, SupportType.Id.ToString());
        var sut = Sut(f, reader);

        await sut.StageAsync(OrderId, TargetId(), [OccupancyChangeBuilder.Add(slotIndex: 4)], Admin, CancellationToken.None);
        await sut.DiscardAsync(OrderId, TargetId(), Admin, CancellationToken.None);

        reader.Reads.Should().Equal(Silo, Silo);
    }

    [Fact]
    public async Task ADeprecatedPoleAssetTypeId_IsAPole_WithoutReadingAnyCatalog()
    {
        var f = Fixture();
        f.Options.PoleAssetTypeIds.Add("LEGACY-POLE");
        var reader = new BySourceReader { Fails = true };
        await SeedAsync(f, Silo, "legacy-pole");

        var view = await Sut(f, reader).GetAsync(OrderId, TargetId(), Admin, CancellationToken.None);

        view.PoleFeatureId.Should().Be(Pole);
        reader.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnavailableCatalog_IsReportedAsUnavailable_NotAsNotAPole_AndNothingIsStaged()
    {
        var f = Fixture();
        var reader = new BySourceReader { Fails = true };
        await SeedAsync(f, Silo, SupportType.Id.ToString());

        var act = () => Sut(f, reader).StageAsync(OrderId, TargetId(), [OccupancyChangeBuilder.Add(slotIndex: 4)], Admin, CancellationToken.None);

        await act.Should().ThrowAsync<SourceAssetTypesUnavailableException>();
        f.ChangeSets.Snapshot().Should().BeEmpty();
    }

    [Fact]
    public async Task TheCallersCancellation_ReachesTheCatalogRead()
    {
        var f = Fixture();
        var reader = new BySourceReader { [Silo] = [SupportType] };
        await SeedAsync(f, Silo, SupportType.Id.ToString());
        using var cts = new CancellationTokenSource();
        reader.BeforeRead = cts.Cancel;

        var act = () => Sut(f, reader).GetAsync(OrderId, TargetId(), Admin, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        reader.Reads.Should().Equal(Silo);
    }

    [Fact]
    public async Task WithoutAReader_OnlyTheDeprecatedIdsArePoles()
    {
        var f = Fixture();
        await SeedAsync(f, null, SupportType.Id.ToString());

        var act = () => Sut(f, reader: null).GetAsync(OrderId, TargetId(), Admin, CancellationToken.None);

        await act.Should().ThrowAsync<TargetIsNotAPoleException>();
    }

    // ── Registration ──────────────────────────────────────────────────────────

    [Fact]
    public void AddOrderOccupancyStaging_UsesTheHostsReader_BeforeItsAssetProvider()
    {
        var reader = new BySourceReader();
        using var provider = Registered(services =>
        {
            services.AddSingleton<ISourceAssetTypeReader>(reader);
            services.AddSingleton<IAssetProvider>(new TestAssetProvider());
        });

        ReaderOf(provider.CreateScope().ServiceProvider.GetRequiredService<OrderOccupancyStagingService>()).Should().BeSameAs(reader);
    }

    [Fact]
    public void AddOrderOccupancyStaging_WithOnlyAnAssetProvider_ReadsTheKernelsTypesFromIt()
    {
        using var provider = Registered(services => services.AddSingleton<IAssetProvider>(new TestAssetProvider()));

        ReaderOf(provider.CreateScope().ServiceProvider.GetRequiredService<OrderOccupancyStagingService>())
            .Should().BeOfType<AssetProviderSourceAssetTypeReader>();
    }

    [Fact]
    public void AddOrderOccupancyStaging_WithNeither_HasNoReader()
    {
        using var provider = Registered(_ => { });

        ReaderOf(provider.CreateScope().ServiceProvider.GetRequiredService<OrderOccupancyStagingService>()).Should().BeNull();
    }

    private static ServiceProvider Registered(Action<IServiceCollection> configure)
    {
        var f = Fixture();
        var services = new ServiceCollection();
        services.AddSingleton<IServiceOrderReader>(f.Orders);
        services.AddSingleton(f.OrderTypes);
        services.AddSingleton(f.Rules);
        services.AddSingleton<IServiceOrderTargetReader>(f.Targets);
        services.AddSingleton<IPoleOccupancyReader>(f.Occupancy);
        services.AddSingleton<IOccupancyChangeSetReader>(f.ChangeSets);
        services.AddSingleton<IOccupancyChangeSetWriter>(f.ChangeSets);
        configure(services);
        services.AddOrderOccupancyStaging();
        return services.BuildServiceProvider();
    }

    private static object? ReaderOf(OrderOccupancyStagingService sut) =>
        typeof(OrderOccupancyStagingService)
            .GetField("_assetTypes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(sut);

    // ── AssetProviderSourceAssetTypeReader ───────────────────────────────────

    [Fact]
    public async Task TheAssetProviderReader_AnswersTheKernel_FromTheProvider()
    {
        var assets = new TestAssetProvider();
        assets.AddAssetType(SupportType);

        var types = await new AssetProviderSourceAssetTypeReader(assets).GetAssetTypesAsync(null, CancellationToken.None);

        types.Should().Contain(t => t.Id == SupportType.Id);
    }

    [Fact]
    public async Task TheAssetProviderReader_CannotAnswerASilo()
    {
        var act = () => new AssetProviderSourceAssetTypeReader(new TestAssetProvider()).GetAssetTypesAsync(Silo, CancellationToken.None);

        (await act.Should().ThrowAsync<SourceAssetTypesUnavailableException>()).Which.Message.Should().Contain(Silo);
    }

    [Fact]
    public async Task TheAssetProviderReader_HonoursCancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => new AssetProviderSourceAssetTypeReader(new TestAssetProvider()).GetAssetTypesAsync(null, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void TheAssetProviderReader_NeedsAProvider()
    {
        ((Action)(() => _ = new AssetProviderSourceAssetTypeReader(null!))).Should().Throw<ArgumentNullException>();
    }

    /// <summary>Answers each source (<c>""</c> = the kernel) from its own list and records every source it was asked for.</summary>
    private sealed class BySourceReader : Dictionary<string, AssetType[]>, ISourceAssetTypeReader
    {
        public BySourceReader() : base(StringComparer.OrdinalIgnoreCase)
        {
        }

        public List<string?> Reads { get; } = [];

        public bool Fails { get; init; }

        public Action? BeforeRead { get; set; }

        public Task<IReadOnlyList<AssetType>> GetAssetTypesAsync(string? sourceTenantDomain, CancellationToken ct)
        {
            Reads.Add(sourceTenantDomain);
            BeforeRead?.Invoke();
            ct.ThrowIfCancellationRequested();
            if (Fails) throw new SourceAssetTypesUnavailableException("The catalog is down.");

            return Task.FromResult<IReadOnlyList<AssetType>>(TryGetValue(sourceTenantDomain ?? "", out var types) ? types : []);
        }
    }
}
