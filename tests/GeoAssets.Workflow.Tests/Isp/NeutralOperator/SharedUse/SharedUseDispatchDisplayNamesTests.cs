using FluentAssertions;
using GeoAssets.NeutralOperator.Application.Organizations;
using GeoAssets.NeutralOperator.Application.SharedUse;
using GeoAssets.NeutralOperator.Domain;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using GeoAssets.Workflow.Targets;
using GeoAssets.Workflow.TestKit;
using Xunit;

namespace GeoAssets.Workflow.Tests.Isp.NeutralOperator.SharedUse;

/// <summary>
/// The display fields of a shared-use plan (XD01-683): each recipient's
/// <see cref="SharedUseDispatchRecipient.OccupantOrganizationName"/>, resolved by <see cref="IOrganizationNameReader"/> in one
/// lookup for the whole preview, and each skipped entry's <see cref="SharedUseSkippedEntry.PoleAlias"/>, taken from the order's
/// own targets — no lookup per recipient or per entry.
/// </summary>
public sealed class SharedUseDispatchDisplayNamesTests
{
    private const string Order = "ord-683";
    private const string PoleType = "pole";

    private static readonly Guid Owner = SharedUseDispatchFixture.Owner;
    private static readonly Guid OccupantOne = new("0c0c0c0c-0000-4000-8000-000000000683");
    private static readonly Guid OccupantTwo = new("0d0d0d0d-0000-4000-8000-000000000683");
    private static readonly Guid OccupantThree = new("0e0e0e0e-0000-4000-8000-000000000683");
    private static readonly Guid Clandestine = new("0f0f0f0f-0000-4000-8000-000000000683");

    private static readonly WorkflowPrincipal Admin = new("dispatcher-1", Owner.ToString(), ["Administrator"], [], []);

    private readonly SharedUseDispatchFixture _fixture = new();

    private SharedUseDispatchService Named(IOrganizationNameReader names) =>
        new(_fixture.Orders, _fixture.OrderTypes, _fixture.Rules, _fixture.Targets, _fixture.Targets, _fixture.Occupancy,
            _fixture.Outbox, _fixture.UnitOfWork, _fixture.Clock, organizationNames: names);

    /// <summary>
    /// A draft pole-work order on two poles: <c>pole-1</c> ("Poste 1") with <see cref="OccupantOne"/>, <see cref="OccupantTwo"/>
    /// and an unidentified occupant; <c>pole-2</c> (no alias) with <see cref="OccupantTwo"/>, <see cref="OccupantThree"/> and an
    /// occupant without an active contract.
    /// </summary>
    private async Task SeedAsync()
    {
        SharedUseOrderTypes.RegisterAll(_fixture.OrderTypes);
        await _fixture.Orders.AddAsync(new ServiceOrder
        {
            Id = Order,
            RowVersion = [],
            Title = "Shared use",
            OrderTypeId = SharedUseOrderTypes.PoleWorkId,
            CreatedBy = "planner-1",
            OrganizationId = Owner,
            CreatedAt = SharedUseDispatchFixture.Now.UtcDateTime.AddDays(-1),
        });
        await _fixture.Targets.AddRangeAsync(Order, [Target("pole-1", "Poste 1"), Target("pole-2", alias: null)], CancellationToken.None);

        await _fixture.Occupancy.ReplaceEntriesAsync(
            "pole-1",
            PoleOccupancy.UnsavedVersion,
            [
                Entry("pole-1", 1).OccupiedBy(OccupantOne).Build(),
                Entry("pole-1", 2).OccupiedBy(OccupantTwo).Build(),
                Entry("pole-1", 3).Unidentified().Build(),
            ],
            CancellationToken.None);
        await _fixture.Occupancy.ReplaceEntriesAsync(
            "pole-2",
            PoleOccupancy.UnsavedVersion,
            [
                Entry("pole-2", 1).OccupiedBy(OccupantTwo).Build(),
                Entry("pole-2", 2).OccupiedBy(OccupantThree).Build(),
                Entry("pole-2", 3).OccupiedBy(Clandestine).WithStatus(PoleAttachmentOccupantStatus.ClandestineUnauthorized).Build(),
            ],
            CancellationToken.None);
    }

    private static ServiceOrderTarget Target(string featureId, string? alias) => new ServiceOrderTargetBuilder()
        .WithId(OrderTargetSelectionService.TargetId(Order, featureId))
        .WithOrderId(Order)
        .WithFeatureId(featureId)
        .WithAlias(alias)
        .WithAssetTypeId(PoleType)
        .WithActivityIds("relocate-attachment")
        .WithOrganizationId(Owner)
        .Build();

    private static PoleOccupancyEntryBuilder Entry(string pole, int slot) =>
        new PoleOccupancyEntryBuilder().ForPole(pole).OwnedBy(Owner).OnSlot(slot);

    [Fact]
    public async Task PreviewAsync_EveryRecipientCarriesItsOrganizationsName_ResolvedInOneLookup()
    {
        await SeedAsync();
        var names = new CountingOrganizationNameReader(new Dictionary<Guid, string>
        {
            [OccupantOne] = "Provedor Um",
            [OccupantTwo] = "Provedor Dois",
            [OccupantThree] = "Provedor Três",
        });
        using var cts = new CancellationTokenSource();

        var preview = await Named(names).PreviewAsync(Order, 1, 50, Admin, cts.Token);

        preview.Recipients.Items.Should().HaveCount(3);
        preview.Recipients.Items.Select(r => (r.OccupantOrganizationId, r.OccupantOrganizationName)).Should().BeEquivalentTo(
        [
            (OccupantOne, "Provedor Um"),
            (OccupantTwo, "Provedor Dois"),
            (OccupantThree, "Provedor Três"),
        ]);
        names.Calls.Should().ContainSingle("the recipients are named in one batch, not one lookup each");
        names.Calls[0].Should().BeEquivalentTo([OccupantOne, OccupantTwo, OccupantThree]);
        names.Tokens.Should().Equal(cts.Token);
    }

    [Fact]
    public async Task PreviewAsync_ARecipientTheReaderCannotResolve_HasNoName()
    {
        await SeedAsync();
        var names = new CountingOrganizationNameReader(new Dictionary<Guid, string> { [OccupantTwo] = "Provedor Dois" });

        var preview = await Named(names).PreviewAsync(Order, 1, 50, Admin, CancellationToken.None);

        preview.Recipients.Items.Single(r => r.OccupantOrganizationId == OccupantTwo).OccupantOrganizationName.Should().Be("Provedor Dois");
        preview.Recipients.Items.Where(r => r.OccupantOrganizationId != OccupantTwo)
            .Should().OnlyContain(r => r.OccupantOrganizationName == null);
        names.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task PreviewAsync_WithoutAReader_NamesNoRecipient()
    {
        await SeedAsync();

        var preview = await _fixture.Sut.PreviewAsync(Order, 1, 50, Admin, CancellationToken.None);

        preview.Recipients.Items.Should().HaveCount(3).And.OnlyContain(r => r.OccupantOrganizationName == null);
    }

    [Fact]
    public async Task PreviewAsync_ARefusedCaller_IsRefusedBeforeAnyNameIsLookedUp()
    {
        await SeedAsync();
        var names = new CountingOrganizationNameReader(new Dictionary<Guid, string>());
        var outsider = new WorkflowPrincipal("outsider-1", OccupantOne.ToString(), ["Administrator"], [], []);

        var act = () => Named(names).PreviewAsync(Order, 1, 50, outsider, CancellationToken.None);

        await act.Should().ThrowAsync<OrderActionDeniedException>();
        names.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSkippedEntriesAsync_EachEntryCarriesItsPolesAlias_FromTheOrdersTargets()
    {
        await SeedAsync();
        var names = new CountingOrganizationNameReader(new Dictionary<Guid, string>());

        var skipped = await Named(names).GetSkippedEntriesAsync(Order, 1, 50, Admin, CancellationToken.None);

        skipped.Items.Select(e => (e.PoleFeatureId, e.SlotIndex, e.Reason, e.PoleAlias)).Should().BeEquivalentTo(
        [
            ("pole-1", (int?)3, SharedUseSkipReason.UnknownOrganization, (string?)"Poste 1"),
            ("pole-2", (int?)3, SharedUseSkipReason.NoActiveContract, (string?)null),
        ]);
        names.Calls.Should().HaveCountLessThanOrEqualTo(1, "the aliases come from the targets the plan already read, never a lookup per entry");
    }

    [Fact]
    public async Task GetSkippedEntriesAsync_WithoutAReader_StillCarriesTheAlias()
    {
        await SeedAsync();

        var skipped = await _fixture.Sut.GetSkippedEntriesAsync(Order, 1, 50, Admin, CancellationToken.None);

        skipped.Items.Single(e => string.Equals(e.PoleFeatureId, "pole-1", StringComparison.Ordinal)).PoleAlias.Should().Be("Poste 1");
    }
}
