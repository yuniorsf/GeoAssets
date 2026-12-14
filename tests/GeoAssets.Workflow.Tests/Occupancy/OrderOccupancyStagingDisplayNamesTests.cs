using FluentAssertions;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Application.Organizations;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using GeoAssets.Workflow.TestKit;
using GeoAssets.Workflow.Tests.Isp.NeutralOperator;
using Xunit;
using static GeoAssets.Workflow.Tests.Occupancy.OccupancyStagingFixture;

namespace GeoAssets.Workflow.Tests.Occupancy;

/// <summary>
/// The display fields of a <see cref="TargetOccupancyView"/> (XD01-683): the pole as people know it
/// (<see cref="TargetOccupancyView.PoleAlias"/>, the target's alias) and the names of every organization the view carries
/// (<see cref="TargetOccupancyView.OrganizationNames"/>) — the pole owner and each occupant of the live pole, the staged
/// changes and the preview — resolved by <see cref="IOrganizationNameReader"/> in one lookup per view, never one per entry.
/// </summary>
public sealed class OrderOccupancyStagingDisplayNamesTests
{
    private const string Alias = "Poste B-42";

    private static readonly Guid OccupantOne = new("0c0c0c0c-0000-4000-8000-000000000683");
    private static readonly Guid OccupantTwo = new("0d0d0d0d-0000-4000-8000-000000000683");
    private static readonly Guid StagedOccupant = OccupancyChangeBuilder.DefaultOccupantOrganizationId;

    private static readonly Dictionary<Guid, string> Directory = new()
    {
        [OrgA] = "Distribuidora A",
        [OccupantOne] = "Provedor Um",
        [OccupantTwo] = "Provedor Dois",
        [StagedOccupant] = "Provedor Encenado",
    };

    private static OrderOccupancyStagingService Named(OccupancyStagingFixture fixture, IOrganizationNameReader names) =>
        new(fixture.Orders, fixture.OrderTypes, fixture.Rules, fixture.Targets, fixture.Occupancy, fixture.ChangeSets, fixture.ChangeSets,
            fixture.Options, fixture.Clock, organizationNames: names);

    /// <summary>An order of organization A with one pole target, named <paramref name="alias"/>.</summary>
    private static async Task SeedOrderAsync(OccupancyStagingFixture fixture, string? alias)
    {
        await fixture.Orders.AddAsync(new ServiceOrder
        {
            Id = OrderId,
            Title = OrderId,
            OrderTypeId = OrderTypeId,
            Status = ServiceOrderStatus.Draft,
            CreatedBy = "creator-1",
            OrganizationId = OrgA,
            CreatedAt = Now.UtcDateTime.AddDays(-1),
        });
        await fixture.Targets.AddRangeAsync(
            OrderId,
            [new ServiceOrderTargetBuilder()
                .WithId(TargetId())
                .WithOrderId(OrderId)
                .WithFeatureId(Pole)
                .WithAlias(alias)
                .WithAssetTypeId(PoleType)
                .WithOrganizationId(OrgA)
                .Build()],
            CancellationToken.None);
    }

    /// <summary>The live pole: <see cref="OccupantOne"/> on slot 1, <see cref="OccupantTwo"/> on slot 2, an unidentified occupant on slot 3.</summary>
    private static Task<PoleOccupancy> OccupyAsync(OccupancyStagingFixture fixture) =>
        fixture.Occupancy.ReplaceEntriesAsync(
            Pole,
            PoleOccupancy.UnsavedVersion,
            [
                new PoleOccupancyEntryBuilder().ForPole(Pole).OwnedBy(OrgA).OnSlot(1).OccupiedBy(OccupantOne).Build(),
                new PoleOccupancyEntryBuilder().ForPole(Pole).OwnedBy(OrgA).OnSlot(2).OccupiedBy(OccupantTwo).Build(),
                new PoleOccupancyEntryBuilder().ForPole(Pole).OwnedBy(OrgA).OnSlot(3).Unidentified().Build(),
            ],
            CancellationToken.None);

    [Fact]
    public async Task GetAsync_NamesThePoleOwnerAndEveryOccupant_LiveAndStaged_InOneLookup()
    {
        var fixture = new OccupancyStagingFixture();
        await SeedOrderAsync(fixture, Alias);
        await OccupyAsync(fixture);
        await fixture.Sut.StageAsync(OrderId, TargetId(), [OccupancyChangeBuilder.Add(slotIndex: 4)], Admin, CancellationToken.None);
        var names = new CountingOrganizationNameReader(Directory);
        using var cts = new CancellationTokenSource();

        var view = await Named(fixture, names).GetAsync(OrderId, TargetId(), Admin, cts.Token);

        names.Calls.Should().ContainSingle("a view resolves all of its organizations in one batch");
        names.Calls[0].Should().BeEquivalentTo([OrgA, OccupantOne, OccupantTwo, StagedOccupant]);
        names.Calls[0].Should().NotContain(Guid.Empty, "an unidentified occupant has no organization to name");
        names.Tokens.Should().Equal(cts.Token);
        view.OrganizationNames.Should().BeEquivalentTo(Directory);
        view.PoleAlias.Should().Be(Alias);
    }

    [Fact]
    public async Task GetAsync_OrganizationsTheReaderCannotResolve_AreAbsent()
    {
        var fixture = new OccupancyStagingFixture();
        await SeedOrderAsync(fixture, Alias);
        await OccupyAsync(fixture);
        var names = new CountingOrganizationNameReader(new Dictionary<Guid, string> { [OccupantOne] = "Provedor Um" });

        var view = await Named(fixture, names).GetAsync(OrderId, TargetId(), Admin, CancellationToken.None);

        names.Calls.Should().ContainSingle();
        view.OrganizationNames.Should().Equal(new Dictionary<Guid, string> { [OccupantOne] = "Provedor Um" });
    }

    [Fact]
    public async Task GetAsync_NothingOnFile_StillNamesThePoleOwner()
    {
        var fixture = new OccupancyStagingFixture();
        await SeedOrderAsync(fixture, Alias);
        var names = new CountingOrganizationNameReader(Directory);

        var view = await Named(fixture, names).GetAsync(OrderId, TargetId(), Admin, CancellationToken.None);

        names.Calls.Should().ContainSingle().Which.Should().BeEquivalentTo([OrgA]);
        view.OrganizationNames.Should().Equal(new Dictionary<Guid, string> { [OrgA] = "Distribuidora A" });
    }

    [Fact]
    public async Task StageAsync_TheViewItAnswers_NamesTheStagedOccupant_InOneLookup()
    {
        var fixture = new OccupancyStagingFixture();
        await SeedOrderAsync(fixture, Alias);
        await OccupyAsync(fixture);
        var names = new CountingOrganizationNameReader(Directory);

        var view = await Named(fixture, names).StageAsync(
            OrderId, TargetId(), [OccupancyChangeBuilder.Add(slotIndex: 4)], Admin, CancellationToken.None);

        names.Calls.Should().ContainSingle();
        view.OrganizationNames.Should().ContainKey(StagedOccupant).WhoseValue.Should().Be("Provedor Encenado");
        view.OrganizationNames.Should().ContainKeys(OrgA, OccupantOne, OccupantTwo);
        view.PoleAlias.Should().Be(Alias);
    }

    [Fact]
    public async Task WithoutAReader_TheViewCarriesTheAlias_AndNoNames()
    {
        var fixture = new OccupancyStagingFixture();
        await SeedOrderAsync(fixture, Alias);
        await OccupyAsync(fixture);

        var view = await fixture.Sut.GetAsync(OrderId, TargetId(), Admin, CancellationToken.None);

        view.PoleAlias.Should().Be(Alias);
        view.OrganizationNames.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task ATargetWithoutAnAlias_HasNoPoleAlias()
    {
        var fixture = new OccupancyStagingFixture();
        await SeedOrderAsync(fixture, alias: null);

        var view = await Named(fixture, new NoOrganizationNameReader()).GetAsync(OrderId, TargetId(), Admin, CancellationToken.None);

        view.PoleAlias.Should().BeNull();
        view.OrganizationNames.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task ARefusedCaller_IsRefusedBeforeAnyNameIsLookedUp()
    {
        var fixture = new OccupancyStagingFixture();
        await SeedOrderAsync(fixture, Alias);
        var names = new CountingOrganizationNameReader(Directory);

        var act = () => Named(fixture, names).GetAsync(OrderId, TargetId(), Outsider, CancellationToken.None);

        await act.Should().ThrowAsync<OrderActionDeniedException>();
        names.Calls.Should().BeEmpty();
    }
}
