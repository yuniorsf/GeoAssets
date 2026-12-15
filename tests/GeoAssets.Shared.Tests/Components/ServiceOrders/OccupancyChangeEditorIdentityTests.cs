using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Domain;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.NeutralOperator.UI.Components.ServiceOrders;
using GeoAssets.Shared.Tests.Components.Admin;
using GeoAssets.Shared.Tests.TestSupport;
using GeoAssets.Workflow.Rules;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.ServiceOrders;

/// <summary>
/// XD01-685 — <see cref="OccupancyChangeEditor"/> names each occupant by its organization's name (from the view's
/// <c>OrganizationNames</c>, else <c>common.unknownOrganization</c>) and each attached cable by its label (else
/// <c>occupancy.cable.unlabeled</c>), with the ids as copy badges; and the entry form picks the occupant organization from
/// a selector (the view's names plus the host's optional <see cref="IOrganizationRepository"/>), typing its id by hand
/// being an explicit switch — the default when there is nobody to pick. The staged change carries the picked id unchanged.
/// </summary>
public sealed class OccupancyChangeEditorIdentityTests : BunitContext
{
    private const string OrderId = "4b5c6d7e-8f9a-4b0c-9d1e-2f3a4b5c6d7e";
    private const string TargetId = "5c6d7e8f-9a0b-4c1d-8e2f-3a4b5c6d7e8f";
    private const string PoleId = "6d7e8f9a-0b1c-4d2e-9f3a-4b5c6d7e8f9a";
    private const string CableId = "7e8f9a0b-1c2d-4e3f-8a4b-5c6d7e8f9a0b";
    private const string ManualIdKey = "occupancy.organization.manualId";

    private static readonly Guid Owner = new("8f9a0b1c-2d3e-4f4a-9b5c-6d7e8f9a0b1c");
    private static readonly Guid NamedOccupant = new("9a0b1c2d-3e4f-4a5b-8c6d-7e8f9a0b1c2d");
    private static readonly Guid UnnamedOccupant = new("0b1c2d3e-4f5a-4b6c-9d7e-8f9a0b1c2d3e");
    private static readonly WorkflowPrincipal Crew = new("crew-1", Owner.ToString(), ["Supervisor"], [], []);
    private static readonly Organization Isp = new() { Id = new("1c2d3e4f-5a6b-4c7d-8e8f-9a0b1c2d3e4f"), Name = "Rede Sul", CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) };

    private readonly RecordingStaging _staging = new();
    private readonly RecordingClipboard _clipboard;

    public OccupancyChangeEditorIdentityTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton<IOrderOccupancyStagingService>(_staging);
        _clipboard = Services.AddIdBadgeServices();
    }

    private static PoleOccupancyEntry Entry(int slot, Guid occupant, string? cable) => new()
    {
        Id = new Guid($"2d3e4f5a-6b7c-4d8e-9f0a-{slot:D12}"),
        PoleFeatureId = PoleId,
        PoleOwnerOrganizationId = Owner,
        SlotIndex = slot,
        Status = PoleAttachmentOccupantStatus.AuthorizedContracted,
        OccupantOrganizationId = occupant,
        OperatorCnpj = "12.345.678/0001-90",
        CableDiameterMm = 12.5m,
        CableLoadDaN = 100m,
        AttachedCableFeatureId = cable,
    };

    private static TargetOccupancyView View(IReadOnlyDictionary<Guid, string>? names)
    {
        var current = OccupancyProjection.From(PoleOccupancy.Create(
            PoleId, Owner, [Entry(1, NamedOccupant, CableId), Entry(2, UnnamedOccupant, cable: null)], 3, default));

        return new TargetOccupancyView
        {
            OrderId = OrderId,
            TargetId = TargetId,
            PoleFeatureId = PoleId,
            PoleAlias = "Poste P-7",
            PoleOwnerOrganizationId = Owner,
            CurrentVersion = 3,
            Current = current,
            Preview = current,
            OrganizationNames = names,
        };
    }

    private static Dictionary<Guid, string> Names() => new() { [Owner] = "Coelba", [NamedOccupant] = "Fibra Norte" };

    private IRenderedComponent<OccupancyChangeEditor> RenderEditor(string? targetLabel = "Poste P-7") =>
        Render<OccupancyChangeEditor>(p => p
            .Add(c => c.OrderId, OrderId)
            .Add(c => c.TargetId, TargetId)
            .Add(c => c.Principal, Crew)
            .Add(c => c.TargetLabel, targetLabel)
            .Add(c => c.CanEdit, true));

    private static IReadOnlyList<IElement> Rows(IRenderedComponent<OccupancyChangeEditor> cut) =>
        cut.FindAll("table.occupancy-table tbody tr");

    private static IReadOnlyList<string> Texts(IElement row, string selector) =>
        [.. row.QuerySelectorAll(selector).Select(e => e.TextContent.Trim())];

    private static void OpenAddOnSlot3(IRenderedComponent<OccupancyChangeEditor> cut) =>
        Rows(cut)[2].QuerySelectorAll("button").Single(b => string.Equals(b.TextContent.Trim(), "occupancy.action.add", StringComparison.Ordinal)).Click();

    /// <summary>
    /// The occupant organization field of the open entry form — the picker or the text input beside the
    /// "type the id by hand" switch.
    /// </summary>
    private static IElement OrganizationField(IRenderedComponent<OccupancyChangeEditor> cut)
    {
        var container = ManualSwitchLabel(cut).Closest(".form-check")!.ParentElement!;
        return container.QuerySelector("select, input:not([type=checkbox])")!;
    }

    private static IElement ManualSwitchLabel(IRenderedComponent<OccupancyChangeEditor> cut) =>
        cut.FindAll("form.occupancy-form label").Single(l => l.TextContent.Contains(ManualIdKey, StringComparison.Ordinal));

    /// <summary>The "type the id by hand" switch.</summary>
    private static IElement? ManualSwitch(IRenderedComponent<OccupancyChangeEditor> cut)
    {
        var label = ManualSwitchLabel(cut);
        return label.GetAttribute("for") is { Length: > 0 } id ? cut.Find($"#{id}") : label.QuerySelector("input");
    }

    private static IReadOnlyList<(string? Value, string Label)> Options(IElement select) =>
        [.. select.QuerySelectorAll("option")
            .Where(o => !string.IsNullOrEmpty(o.GetAttribute("value")))
            .Select(o => (o.GetAttribute("value"), o.TextContent.Trim()))];

    private void ApplyAndSave(IRenderedComponent<OccupancyChangeEditor> cut)
    {
        cut.Find("form.occupancy-form").Submit();
        cut.Find(".occupancy-editor-actions button.btn-primary").Click();
        cut.WaitForAssertion(() => _staging.Staged.Should().ContainSingle());
    }

    // ── The table ─────────────────────────────────────────────────────────────

    [Fact]
    public void Occupants_AreNamedByTheirOrganization_OrTheUnknownFallback_EachWithABadgeOfItsId()
    {
        _staging.View = View(Names());

        var cut = RenderEditor();

        cut.ShouldShowNoRawGuid();
        var rows = Rows(cut);
        Texts(rows[0], ".entity-identity-label").Should().Contain("Fibra Norte");
        rows[0].ShouldHaveIdBadgeFor(NamedOccupant.ToString("D"));
        Texts(rows[1], ".entity-identity-fallback").Should().Contain("common.unknownOrganization");
        rows[1].ShouldHaveIdBadgeFor(UnnamedOccupant.ToString("D"));
    }

    [Fact]
    public void Occupants_WithoutAnyOrganizationNames_AreTheUnknownFallback_NeverARawGuid()
    {
        _staging.View = View(names: null);

        var cut = RenderEditor();

        cut.ShouldShowNoRawGuid();
        Texts(Rows(cut)[0], ".entity-identity-fallback").Should().Contain("common.unknownOrganization");
        Rows(cut)[0].ShouldHaveIdBadgeFor(NamedOccupant.ToString("D"));
    }

    [Fact]
    public void AnAttachedCable_WithoutALabel_IsTheUnlabeledFallback_WithABadgeOfItsFeatureId()
    {
        _staging.View = View(Names());

        var cut = RenderEditor();

        cut.ShouldShowNoRawGuid();
        Texts(Rows(cut)[0], ".entity-identity-fallback").Should().Contain("occupancy.cable.unlabeled");
        Rows(cut)[0].ShouldHaveIdBadgeFor(CableId);
        Rows(cut)[1].IdBadgesFor(CableId).Should().BeEmpty("slot 2 has no attached cable");
    }

    [Fact]
    public void CopyingTheCablesBadge_CopiesItsWholeFeatureId()
    {
        _staging.View = View(Names());
        var cut = RenderEditor();

        Rows(cut)[0].IdBadgesFor(CableId)[0].Click();

        _clipboard.Copied.Should().Equal(CableId);
    }

    [Fact]
    public void TheHeading_WithoutATargetLabel_NeverShowsThePolesRawId()
    {
        _staging.View = View(Names());

        var cut = RenderEditor(targetLabel: null);

        cut.Find(".occupancy-editor-title").ShouldShowNoRawGuid();
    }

    // ── The organization selector ─────────────────────────────────────────────

    [Fact]
    public void TheEntryForm_PicksTheOrganizationByName_FromTheViewsNamesAndTheRepository_TheValueBeingTheId()
    {
        _staging.View = View(Names());
        Services.AddSingleton<IOrganizationRepository>(new FixedOrganizationRepository(Isp));
        var cut = RenderEditor();

        OpenAddOnSlot3(cut);

        var field = OrganizationField(cut);
        field.TagName.Should().BeEquivalentTo("select");
        field.ClassList.Should().Contain("form-select");
        Options(field).Should().BeEquivalentTo(new (string?, string)[]
        {
            (Owner.ToString("D"), "Coelba"),
            (NamedOccupant.ToString("D"), "Fibra Norte"),
            (Isp.Id.ToString("D"), "Rede Sul"),
        });
        ManualSwitch(cut).Should().NotBeNull();
        ManualSwitch(cut)!.HasAttribute("checked").Should().BeFalse("picking is the default when there is someone to pick");
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void ARepositoryThatFails_IsIgnored_TheViewsNamesStillOffered()
    {
        _staging.View = View(Names());
        Services.AddSingleton<IOrganizationRepository>(new FailingOrganizationRepository());
        var cut = RenderEditor();

        OpenAddOnSlot3(cut);

        Options(OrganizationField(cut)).Select(o => o.Label).Should().BeEquivalentTo("Coelba", "Fibra Norte");
    }

    [Fact]
    public void PickingAnOrganization_StagesItsIdUnchanged()
    {
        _staging.View = View(Names());
        Services.AddSingleton<IOrganizationRepository>(new FixedOrganizationRepository(Isp));
        var cut = RenderEditor();
        OpenAddOnSlot3(cut);

        OrganizationField(cut).Change(Isp.Id.ToString("D"));
        ApplyAndSave(cut);

        var change = _staging.Staged.Single().Should().ContainSingle().Subject;
        change.Kind.Should().Be(OccupancyChangeKind.Add);
        change.SlotIndex.Should().Be(3);
        change.OccupantOrganizationId.Should().Be(Isp.Id);
    }

    [Fact]
    public void TheManualSwitch_ShowsTheTextInput_WhoseIdIsStagedAsTyped()
    {
        _staging.View = View(Names());
        var cut = RenderEditor();
        OpenAddOnSlot3(cut);

        ManualSwitch(cut)!.Change(true);

        var input = OrganizationField(cut);
        input.TagName.Should().BeEquivalentTo("input");
        input.GetAttribute("type").Should().Be("text");
        var typed = Guid.Parse("3e4f5a6b-7c8d-4e9f-8a0b-1c2d3e4f5a6b");
        input.Change(typed.ToString("D"));
        ApplyAndSave(cut);

        _staging.Staged.Single().Single().OccupantOrganizationId.Should().Be(typed);
    }

    [Fact]
    public void WithNobodyToPick_TheOrganizationIsTypedByHand_ByDefault()
    {
        _staging.View = View(names: null);
        var cut = RenderEditor();

        OpenAddOnSlot3(cut);

        var input = OrganizationField(cut);
        input.TagName.Should().BeEquivalentTo("input");
        input.GetAttribute("type").Should().Be("text");
        if (ManualSwitch(cut) is { } manual)
            manual.HasAttribute("checked").Should().BeTrue("typing the id is the only way when nobody can be picked");
    }

    [Fact]
    public void LeavingTheOrganizationUnpicked_StagesNoOrganization()
    {
        _staging.View = View(Names());
        var cut = RenderEditor();
        OpenAddOnSlot3(cut);

        ApplyAndSave(cut);

        _staging.Staged.Single().Single().OccupantOrganizationId.Should().BeNull();
    }

    private sealed class RecordingStaging : IOrderOccupancyStagingService
    {
        public TargetOccupancyView View { get; set; } = null!;
        public List<IReadOnlyCollection<OccupancyChange>> Staged { get; } = [];

        public Task<TargetOccupancyView> GetAsync(string orderId, string targetId, WorkflowPrincipal principal, CancellationToken ct) =>
            Task.FromResult(View);

        public Task<PagedResult<OccupancyChangeSetView>> GetPageAsync(
            string orderId, int page, int pageSize, OccupancyChangeSetStatus? status, WorkflowPrincipal principal, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<TargetOccupancyView> StageAsync(
            string orderId, string targetId, IReadOnlyCollection<OccupancyChange> changes, WorkflowPrincipal principal, CancellationToken ct)
        {
            Staged.Add(changes);
            return Task.FromResult(View);
        }

        public Task<bool> DiscardAsync(string orderId, string targetId, WorkflowPrincipal principal, CancellationToken ct) =>
            Task.FromResult(true);

        public Task<int> DiscardAllAsync(string orderId, WorkflowPrincipal principal, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FailingOrganizationRepository : IOrganizationRepository
    {
        public Task<IReadOnlyList<Organization>> GetAllAsync(CancellationToken ct = default) => throw new HttpRequestException("down");
        public Task<Organization?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new HttpRequestException("down");
        public Task<Organization?> GetBySlugAsync(string slug, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AppUser>> GetUsersAsync(Guid organizationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(Organization organization, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(Organization organization, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
