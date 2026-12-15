using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.NeutralOperator.Application;
using GeoAssets.NeutralOperator.UI.Pages.Isp;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using GeoAssets.Shared.Tests.TestSupport;
using GeoAssets.Workflow.Orders;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Isp;

/// <summary>
/// XD01-685 — the ISP <see cref="TenantPortal"/> shows a flagged notice by its title (else
/// <c>isp.tenantPortal.flaggedNotices.untitled</c>) and an attachment request's pole by its name (else
/// <c>common.unnamedAsset</c>), never by a raw id, the ids reachable as copy badges; and a request's pole is picked by name
/// from a search, the pole's id being what is submitted, typing it by hand staying an explicit switch — the only way when
/// there is nothing to search.
/// </summary>
public sealed class TenantPortalIdentityTests : BunitContext
{
    private const string NamedPole = "4d5e6f7a-8b9c-4d0e-9f1a-2b3c4d5e6f7a";
    private const string UnnamedPole = "5e6f7a8b-9c0d-4e1f-8a2b-3c4d5e6f7a8b";
    private const string PickedPole = "6f7a8b9c-0d1e-4f2a-9b3c-4d5e6f7a8b9c";
    private const string TitledNotice = "7a8b9c0d-1e2f-4a3b-8c4d-5e6f7a8b9c0d";
    private const string UntitledNotice = "8b9c0d1e-2f3a-4b4c-9d5e-6f7a8b9c0d1e";

    private readonly RecordingPortalClient _client = new();
    private readonly TestAssetProvider _provider = new();
    private readonly RecordingClipboard _clipboard;

    public TenantPortalIdentityTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton<ITenantPortalRestClient>(_client);
        _clipboard = Services.AddIdBadgeServices();

        _client.Requests.Add(Request("9c0d1e2f-3a4b-4c5d-8e6f-7a8b9c0d1e2f", NamedPole));
        _client.Requests.Add(Request("0d1e2f3a-4b5c-4d6e-9f7a-8b9c0d1e2f3a", UnnamedPole));
        _client.Notices.Add(new ServiceOrder { Id = TitledNotice, Title = "Cabo clandestino — Poste P-9", Status = "CaboARevelia" });
        _client.Notices.Add(new ServiceOrder { Id = UntitledNotice, Title = string.Empty, Status = "CaboARevelia" });
    }

    private static ServiceOrder Request(string id, string poleId) => new()
    {
        Id = id,
        Title = "Attachment request",
        Description = "Drop cable",
        Status = ServiceOrderStatus.Pending,
        Attributes = new Dictionary<string, string>(StringComparer.Ordinal) { [TenantAttachmentRequestOrderTypes.PoleFeatureIdAttribute] = poleId },
    };

    private static GeoFeature Pole(string id, string name) => new()
    {
        Id = id,
        Geometry = new GeoPoint(-38.5, -12.9),
        Properties = new GeoFeatureProperties { Name = name, AssetTypeId = "pole" },
    };

    private void WithPoles()
    {
        _provider.Add(Pole(NamedPole, "Poste P-9"));
        _provider.Add(Pole(PickedPole, "Poste P-21"));
        Services.AddSingleton<IAssetProvider>(_provider);
    }

    private IRenderedComponent<TenantPortal> RenderPortal()
    {
        var cut = Render<TenantPortal>();
        cut.WaitForAssertion(() => cut.FindAll("table").Should().HaveCount(2));
        return cut;
    }

    private static IElement Table(IRenderedComponent<TenantPortal> cut, string titleKey) =>
        cut.FindAll("section").Single(s => string.Equals(s.QuerySelector("h2")?.TextContent.Trim(), titleKey, StringComparison.Ordinal))
            .QuerySelector("table")!;

    private static IElement DescriptionInput(IRenderedComponent<TenantPortal> cut) =>
        cut.FindAll(".form-group")
            .Single(g => g.QuerySelector("label")?.TextContent.Contains("attachmentRequests.description", StringComparison.Ordinal) == true)
            .QuerySelector("input")!;

    private static void Submit(IRenderedComponent<TenantPortal> cut) => cut.Find(".form-actions button.btn-primary").Click();

    // ── Flagged notices ───────────────────────────────────────────────────────

    [Fact]
    public void FlaggedNotices_AreTheirTitles_OrTheUntitledFallback_EachWithABadgeOfItsId()
    {
        var cut = RenderPortal();

        cut.ShouldShowNoRawGuid();
        var rows = Table(cut, "isp.tenantPortal.flaggedNotices.title").QuerySelectorAll("tbody tr");
        rows.Should().HaveCount(2);
        rows[0].QuerySelector(".entity-identity-label")!.TextContent.Should().Be("Cabo clandestino — Poste P-9");
        rows[0].ShouldHaveIdBadgeFor(TitledNotice);
        rows[1].QuerySelector(".entity-identity-fallback")!.TextContent.Should().Be("isp.tenantPortal.flaggedNotices.untitled");
        rows[1].ShouldHaveIdBadgeFor(UntitledNotice);
    }

    [Fact]
    public void FlaggedNotices_CopyingABadge_CopiesTheWholeNoticeId()
    {
        var cut = RenderPortal();

        Table(cut, "isp.tenantPortal.flaggedNotices.title").IdBadgesFor(UntitledNotice)[0].Click();

        _clipboard.Copied.Should().Equal(UntitledNotice);
    }

    [Fact]
    public void Disputing_StillSendsTheNoticesId()
    {
        var cut = RenderPortal();
        var row = Table(cut, "isp.tenantPortal.flaggedNotices.title").QuerySelectorAll("tbody tr")[0];

        row.QuerySelectorAll("button").Single(b => b.TextContent.Contains("disputeStart", StringComparison.Ordinal)).Click();
        Table(cut, "isp.tenantPortal.flaggedNotices.title").QuerySelector("tbody tr input")!.Change("evidence-1");
        Table(cut, "isp.tenantPortal.flaggedNotices.title").QuerySelectorAll("button")
            .Single(b => b.TextContent.Contains("disputeSubmit", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => _client.Disputes.Should().Equal((TitledNotice, "evidence-1")));
    }

    // ── Attachment requests ───────────────────────────────────────────────────

    [Fact]
    public void AttachmentRequests_NameTheirPoleFromTheHostsFeatures_OrTheUnnamedFallback_EachWithABadgeOfThePolesId()
    {
        WithPoles();

        var cut = RenderPortal();

        cut.ShouldShowNoRawGuid();
        var rows = Table(cut, "isp.tenantPortal.attachmentRequests.title").QuerySelectorAll("tbody tr");
        rows.Should().HaveCount(2);
        rows[0].QuerySelector(".entity-identity-label")!.TextContent.Should().Be("Poste P-9");
        rows[0].ShouldHaveIdBadgeFor(NamedPole);
        rows[1].QuerySelector(".entity-identity-fallback")!.TextContent.Should().Be("common.unnamedAsset");
        rows[1].ShouldHaveIdBadgeFor(UnnamedPole);
    }

    [Fact]
    public void AttachmentRequests_WithoutAnyFeatureSource_AreTheUnnamedFallback_NeverARawGuid()
    {
        var cut = RenderPortal();

        cut.ShouldShowNoRawGuid();
        var rows = Table(cut, "isp.tenantPortal.attachmentRequests.title").QuerySelectorAll("tbody tr");
        rows.Select(r => r.QuerySelector(".entity-identity-fallback")?.TextContent).Should().OnlyContain(t => string.Equals(t, "common.unnamedAsset", StringComparison.Ordinal));
        rows[0].ShouldHaveIdBadgeFor(NamedPole);
        rows[1].ShouldHaveIdBadgeFor(UnnamedPole);
    }

    // ── The pole selector ─────────────────────────────────────────────────────

    [Fact]
    public void ThePoleSelector_SearchesPolesByName_ShowsTheirNames_AndSubmitsThePickedPolesId()
    {
        WithPoles();
        var cut = RenderPortal();

        cut.Find("#tenant-portal-pole").Input("P-21");

        var candidates = cut.FindAll(".tenant-portal-pole-results [role=option]");
        candidates.Select(c => c.TextContent.Trim()).Should().Equal("Poste P-21");
        cut.ShouldShowNoRawGuid();

        candidates[0].Click();

        var selected = cut.Find(".tenant-portal-pole-selected");
        selected.QuerySelector(".entity-identity-label")!.TextContent.Should().Be("Poste P-21");
        selected.ShouldHaveIdBadgeFor(PickedPole);
        cut.ShouldShowNoRawGuid();

        DescriptionInput(cut).Change("New drop");
        Submit(cut);

        cut.WaitForAssertion(() => _client.Submitted.Should().Equal((PickedPole, "New drop")));
    }

    [Fact]
    public void WithoutAFeatureSource_ThePoleSelector_OffersThePolesOfTheCallersRequests_AndSubmitsThePickedId()
    {
        var cut = RenderPortal();

        cut.Find("#tenant-portal-pole").Input(UnnamedPole);

        var candidates = cut.FindAll(".tenant-portal-pole-results [role=option]");
        candidates.Select(c => c.TextContent.Trim()).Should().Equal("common.unnamedAsset");
        cut.ShouldShowNoRawGuid();
        candidates[0].Click();
        cut.Find(".tenant-portal-pole-selected").ShouldHaveIdBadgeFor(UnnamedPole);
        DescriptionInput(cut).Change("Known pole");
        Submit(cut);

        cut.WaitForAssertion(() => _client.Submitted.Should().Equal((UnnamedPole, "Known pole")));
    }

    [Fact]
    public void TheManualSwitch_ShowsAPlainIdInput_WhoseIdIsSubmittedAsTyped()
    {
        WithPoles();
        var cut = RenderPortal();
        cut.Find("#tenant-portal-pole-manual").HasAttribute("checked").Should().BeFalse("picking is the default when there is something to search");

        cut.Find("#tenant-portal-pole-manual").Change(true);
        cut.Find("#tenant-portal-pole").Change("pole-typed-7");
        DescriptionInput(cut).Change("Typed");
        Submit(cut);

        cut.WaitForAssertion(() => _client.Submitted.Should().Equal(("pole-typed-7", "Typed")));
    }

    [Fact]
    public void WithNothingToSearch_ThePolesIdIsTypedByHand_ByDefault()
    {
        _client.Requests.Clear();
        var cut = Render<TenantPortal>();
        cut.WaitForAssertion(() => cut.FindAll("#tenant-portal-pole").Should().ContainSingle());

        cut.Find("#tenant-portal-pole").GetAttribute("type").Should().NotBe("search");
        cut.FindAll("#tenant-portal-pole-manual").Should().BeEmpty();
        cut.Find("#tenant-portal-pole").Change("pole-typed-8");
        DescriptionInput(cut).Change("No source");
        Submit(cut);

        cut.WaitForAssertion(() => _client.Submitted.Should().Equal(("pole-typed-8", "No source")));
    }

    private sealed class RecordingPortalClient : ITenantPortalRestClient
    {
        public List<ServiceOrder> Requests { get; } = [];
        public List<ServiceOrder> Notices { get; } = [];
        public List<(string PoleFeatureId, string Description)> Submitted { get; } = [];
        public List<(string OrderId, string Evidence)> Disputes { get; } = [];

        public Task<ServiceOrder> SubmitAttachmentRequestAsync(string poleFeatureId, string description, CancellationToken ct = default)
        {
            Submitted.Add((poleFeatureId, description));
            return Task.FromResult(new ServiceOrder { Title = "Attachment request" });
        }

        public Task<IReadOnlyList<ServiceOrder>> GetMyAttachmentRequestsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ServiceOrder>>([.. Requests]);

        public Task<IReadOnlyList<ServiceOrder>> GetFlaggedNoticesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ServiceOrder>>([.. Notices]);

        public Task SubmitDisputeAsync(string serviceOrderId, string evidenceReference, CancellationToken ct = default)
        {
            Disputes.Add((serviceOrderId, evidenceReference));
            return Task.CompletedTask;
        }
    }
}
