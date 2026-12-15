using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.NeutralOperator.Application.SharedUse;
using GeoAssets.NeutralOperator.Domain;
using GeoAssets.NeutralOperator.UI.Components.ServiceOrders;
using GeoAssets.Shared.Tests.TestSupport;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.ServiceOrders;

/// <summary>
/// XD01-685 — <see cref="SharedUseDispatchDialog"/> names each recipient by its occupant organization's name (else
/// <c>common.unknownOrganization</c>) and each skipped attachment by its pole's alias (else <c>common.unnamedAsset</c>),
/// never by a raw id; the ids stay reachable as copy badges.
/// </summary>
public sealed class SharedUseDispatchDialogIdentityTests : BunitContext
{
    private const string OrderId = "5e6f7a8b-9c0d-4e1f-8a2b-3c4d5e6f7a8b";
    private const string NamedPole = "6f7a8b9c-0d1e-4f2a-9b3c-4d5e6f7a8b9c";
    private const string UnnamedPole = "7a8b9c0d-1e2f-4a3b-8c4d-5e6f7a8b9c0d";

    private static readonly Guid NamedOccupant = new("8b9c0d1e-2f3a-4b4c-9d5e-6f7a8b9c0d1e");
    private static readonly Guid UnnamedOccupant = new("9c0d1e2f-3a4b-4c5d-8e6f-7a8b9c0d1e2f");
    private static readonly WorkflowPrincipal Supervisor = new("sup-1", "a0b1c2d3-e4f5-4a6b-8c7d-8e9f0a1b2c3d", ["Supervisor"], [], []);

    private readonly FixedPlans _plans = new();
    private readonly RecordingClipboard _clipboard;

    public SharedUseDispatchDialogIdentityTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton<ISharedUseDispatchPlanReader>(_plans);
        Services.AddSingleton<ISharedUseDispatchService>(new UnusedDispatcher());
        _clipboard = Services.AddIdBadgeServices();
    }

    private IRenderedComponent<SharedUseDispatchDialog> RenderDialog() =>
        Render<SharedUseDispatchDialog>(p => p
            .Add(c => c.Visible, true)
            .Add(c => c.Order, new ServiceOrder { Id = OrderId, Title = "Shared use", OrderTypeId = SharedUseOrderTypes.PoleWorkId })
            .Add(c => c.Principal, Supervisor));

    [Fact]
    public void Recipients_AreNamedByTheirOrganization_OrTheUnknownFallback_EachWithABadgeOfItsId()
    {
        var cut = RenderDialog();

        cut.ShouldShowNoRawGuid();
        var rows = cut.FindAll("table.shared-use-table tbody tr");
        rows.Should().HaveCount(2);
        rows[0].QuerySelector("th .entity-identity-label")!.TextContent.Should().Be("Fibra Norte");
        rows[0].ShouldHaveIdBadgeFor(NamedOccupant.ToString("D"));
        rows[1].QuerySelector("th .entity-identity-fallback")!.TextContent.Should().Be("common.unknownOrganization");
        rows[1].ShouldHaveIdBadgeFor(UnnamedOccupant.ToString("D"));
    }

    [Fact]
    public void Recipients_CopyingABadge_CopiesTheWholeOrganizationId()
    {
        var cut = RenderDialog();

        cut.FindAll("table.shared-use-table tbody tr")[1].QuerySelector(".entity-id-badge")!.Click();

        _clipboard.Copied.Should().Equal(UnnamedOccupant.ToString("D"));
    }

    [Fact]
    public void Skipped_AreNamedByTheirPolesAlias_OrTheUnnamedFallback_EachWithABadgeOfThePolesId()
    {
        var cut = RenderDialog();

        cut.Find("button.shared-use-toggle").Click();

        cut.WaitForAssertion(() => cut.FindAll("#shared-use-skipped tbody tr").Should().HaveCount(2));
        cut.ShouldShowNoRawGuid();
        var rows = cut.FindAll("#shared-use-skipped tbody tr");
        rows[0].QuerySelector("th .entity-identity-label")!.TextContent.Should().Be("Poste P-12");
        rows[0].ShouldHaveIdBadgeFor(NamedPole);
        rows[1].QuerySelector("th .entity-identity-fallback")!.TextContent.Should().Be("common.unnamedAsset");
        rows[1].ShouldHaveIdBadgeFor(UnnamedPole);
    }

    [Fact]
    public void Skipped_AnAliasThatIsTheRawPoleId_IsTheUnnamedFallback()
    {
        _plans.Skipped = [new SharedUseSkippedEntry(UnnamedPole, Guid.NewGuid(), 2, PoleAttachmentOccupantStatus.ClandestineUnauthorized, SharedUseSkipReason.NoActiveContract) { PoleAlias = UnnamedPole }];
        var cut = RenderDialog();

        cut.Find("button.shared-use-toggle").Click();

        cut.WaitForAssertion(() => cut.FindAll("#shared-use-skipped tbody tr").Should().ContainSingle());
        cut.ShouldShowNoRawGuid();
        cut.Find("#shared-use-skipped tbody th .entity-identity-fallback").TextContent.Should().Be("common.unnamedAsset");
    }

    private sealed class FixedPlans : ISharedUseDispatchPlanReader
    {
        public IReadOnlyList<SharedUseSkippedEntry> Skipped { get; set; } =
        [
            new(NamedPole, new Guid("0d1e2f3a-4b5c-4d6e-9f7a-8b9c0d1e2f3a"), 3, PoleAttachmentOccupantStatus.AbandonedDeadDrop, SharedUseSkipReason.NoActiveContract) { PoleAlias = "Poste P-12" },
            new(UnnamedPole, new Guid("1e2f3a4b-5c6d-4e7f-8a8b-9c0d1e2f3a4b"), null, PoleAttachmentOccupantStatus.ClandestineUnauthorized, SharedUseSkipReason.NoActiveContract),
        ];

        public Task<SharedUseDispatchPreview> PreviewAsync(string orderId, int page, int pageSize, WorkflowPrincipal principal, CancellationToken ct) =>
            Task.FromResult(new SharedUseDispatchPreview
            {
                OrderId = orderId,
                OrderTypeId = SharedUseOrderTypes.PoleWorkId,
                ChildOrderTypeId = SharedUseOrderTypes.OccupantNoticeId,
                RowVersion = [1],
                StatusAfterDispatch = ServiceOrderStatus.InProgress,
                TargetCount = 2,
                BlockedTargetCount = 0,
                TargetsWithoutActivityCount = 0,
                UnnotifiablePoleCount = 0,
                SkippedEntryCount = Skipped.Count,
                NewRecipientCount = 1,
                CanDispatch = true,
                Recipients = new PagedResult<SharedUseDispatchRecipient>
                {
                    Items =
                    [
                        new(NamedOccupant, "2f3a4b5c-6d7e-4f8a-9b9c-0d1e2f3a4b5c", 2, AlreadyDispatched: false) { OccupantOrganizationName = "Fibra Norte" },
                        new(UnnamedOccupant, "3a4b5c6d-7e8f-4a9b-8c0d-1e2f3a4b5c6d", 1, AlreadyDispatched: true),
                    ],
                    TotalCount = 2,
                },
            });

        public Task<PagedResult<SharedUseSkippedEntry>> GetSkippedEntriesAsync(string orderId, int page, int pageSize, WorkflowPrincipal principal, CancellationToken ct) =>
            Task.FromResult(new PagedResult<SharedUseSkippedEntry> { Items = Skipped, TotalCount = Skipped.Count });

        public Task<PagedResult<string>> GetUnnotifiablePolesAsync(string orderId, int page, int pageSize, WorkflowPrincipal principal, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class UnusedDispatcher : ISharedUseDispatchService
    {
        public Task<SharedUseDispatchResult> DispatchAsync(string orderId, byte[] expectedRowVersion, WorkflowPrincipal principal, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
