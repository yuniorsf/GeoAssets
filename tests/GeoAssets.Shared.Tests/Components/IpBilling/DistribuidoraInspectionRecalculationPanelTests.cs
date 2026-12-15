using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Recalculation;
using GeoAssets.IpBilling.Repositories;
using GeoAssets.IpBilling.UI.Components;
using GeoAssets.Shared.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.IpBilling;

/// <summary>
/// XD01-320: <see cref="DistribuidoraInspectionRecalculationPanel"/> — the lamp-detail "required from" competência
/// (save, clear, invalid input), the <c>ip-billing:ledger-manual</c> gate, the preview table, Apply only for a preview
/// with postings and no error, the applied / stale / blocked answers, and the paged correction history.
/// </summary>
public sealed class DistribuidoraInspectionRecalculationPanelTests : BunitContext
{
    private const string Recalc = "admin.ipBilling.distribuidoras.recalc";
    private const string CopyIdTooltip = "common.copyIdTooltip:";

    private readonly Distribuidora _distribuidora = new() { OrganizationId = Guid.NewGuid(), Name = "Enel SP", LampDetailRequiredFrom = "2025-06" };
    private readonly FakeRecalculationClient _client = new();

    private sealed class ArgsLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => args.Length == 0 ? key : $"{key}:{string.Join('|', args)}";
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    private sealed class Permissions(params string[] permissions) : IGeoAuthorizationService
    {
        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) =>
            Task.FromResult(permissions.Contains(permissionCode, StringComparer.Ordinal));

        public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class SingleDistribuidoraRepository(Distribuidora distribuidora) : IDistribuidoraRepository
    {
        public Task<Distribuidora?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(id == distribuidora.Id ? distribuidora : null);

        public Task<PagedResult<Distribuidora>> GetPageAsync(int page, int pageSize, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(Distribuidora distribuidora, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(Distribuidora distribuidora, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeRecalculationClient : IInspectionRecalculationRestClient
    {
        public Func<InspectionRecalculationPreview> Preview { get; set; } = () => throw new InvalidOperationException("Preview was not expected.");

        public Func<string, InspectionRecalculationRun> Apply { get; set; } = _ => throw new InvalidOperationException("Apply was not expected.");

        public Func<int, int, PagedResult<FaturamentoPostingCorrection>> Corrections { get; set; } =
            (_, _) => new PagedResult<FaturamentoPostingCorrection> { Items = [], TotalCount = 0 };

        public Exception? SetFailure { get; set; }

        public List<string> ApplyTokens { get; } = [];

        public List<(int Page, int PageSize)> CorrectionPages { get; } = [];

        public List<string?> RequiredFromWrites { get; } = [];

        public int PreviewCalls { get; private set; }

        public Task<InspectionRecalculationPreview> PreviewAsync(Guid distribuidoraId, CancellationToken ct = default)
        {
            PreviewCalls++;
            return Task.FromResult(Preview());
        }

        public Task<InspectionRecalculationRun> ApplyAsync(Guid distribuidoraId, string token, CancellationToken ct = default)
        {
            ApplyTokens.Add(token);
            return Task.FromResult(Apply(token));
        }

        public Task<PagedResult<FaturamentoPostingCorrection>> GetCorrectionsPageAsync(
            Guid distribuidoraId, int page, int pageSize, CancellationToken ct = default)
        {
            CorrectionPages.Add((page, pageSize));
            return Task.FromResult(Corrections(page, pageSize));
        }

        public Task SetLampDetailRequiredFromAsync(Guid distribuidoraId, string? competencia, CancellationToken ct = default)
        {
            if (SetFailure is not null) return Task.FromException(SetFailure);
            RequiredFromWrites.Add(competencia);
            return Task.CompletedTask;
        }
    }

    private static InspectionRecalculationItem Item(
        string orderId, InspectionRecalculationOutcome outcome = InspectionRecalculationOutcome.Applied, bool provisional = false) => new(
        PostingId: Guid.NewGuid(),
        ServiceOrderId: orderId,
        MunicipioId: Guid.NewGuid(),
        Competencia: "2026-03",
        WasProvisional: provisional,
        OldKwh: 10m,
        NewKwh: 12m,
        DifferenceKwh: outcome == InspectionRecalculationOutcome.Applied ? 2m : 0m,
        Outcome: outcome,
        OldWindow: null,
        NewWindow: new InspectionRetroactiveWindow(120, "2025-11"),
        StandardWattsPerPoint: null,
        SupersededByPostingId: null);

    private static InspectionRecalculationItem FailedItem(string orderId) => new(
        PostingId: Guid.NewGuid(),
        ServiceOrderId: orderId,
        MunicipioId: Guid.NewGuid(),
        Competencia: "2026-04",
        WasProvisional: true,
        OldKwh: 10m,
        NewKwh: null,
        DifferenceKwh: 0m,
        Outcome: null,
        OldWindow: null,
        NewWindow: null,
        StandardWattsPerPoint: null,
        SupersededByPostingId: null,
        ErrorCode: InspectionRecalculationService.LampNotInChart,
        ErrorMessage: "MV 400 W is not in the chart");

    private InspectionRecalculationPreview Preview(string token, string? blockingError = null, params InspectionRecalculationItem[] items) =>
        new(_distribuidora.Id, token, items, blockingError);

    private static FaturamentoPostingCorrection Correction(string orderId) => new()
    {
        RunId = Guid.NewGuid(),
        DistribuidoraId = Guid.NewGuid(),
        PostingId = Guid.NewGuid(),
        ServiceOrderId = orderId,
        MunicipioId = Guid.NewGuid(),
        Competencia = "2026-03",
        Outcome = InspectionRecalculationOutcome.Applied,
        OldKwh = 10m,
        NewKwh = 12m,
        DifferenceKwh = 2m,
        RequestedBy = "ana",
        AppliedAt = new DateTimeOffset(2026, 12, 14, 10, 30, 0, TimeSpan.Zero),
    };

    private IRenderedComponent<DistribuidoraInspectionRecalculationPanel> RenderPanel(params string[] permissions)
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsLocalizer());
        Services.AddIdBadgeServices();
        Services.AddSingleton<IInspectionRecalculationRestClient>(_client);
        Services.AddSingleton<IDistribuidoraRepository>(new SingleDistribuidoraRepository(_distribuidora));
        Services.AddSingleton<IGeoAuthorizationService>(new Permissions(permissions));
        return Render<DistribuidoraInspectionRecalculationPanel>(p => p.Add(c => c.DistribuidoraId, _distribuidora.Id));
    }

    private IRenderedComponent<DistribuidoraInspectionRecalculationPanel> RenderWithLedger() =>
        RenderPanel(DistribuidoraInspectionRecalculationPanel.LedgerPermission);

    private static IElement Button(IRenderedComponent<DistribuidoraInspectionRecalculationPanel> cut, string key) =>
        cut.FindAll("button").Single(b => string.Equals(b.TextContent.Trim(), key, StringComparison.Ordinal));

    private static IElement PreviewButton(IRenderedComponent<DistribuidoraInspectionRecalculationPanel> cut) => Button(cut, $"{Recalc}.preview");

    private static IElement ApplyButton(IRenderedComponent<DistribuidoraInspectionRecalculationPanel> cut) => Button(cut, $"{Recalc}.apply");

    private static IReadOnlyList<string?> PreviewOrderIds(IRenderedComponent<DistribuidoraInspectionRecalculationPanel> cut) =>
        [.. cut.FindAll("table")[0].QuerySelectorAll("tbody tr").Select(r => BadgeId(r.QuerySelector("td")!))];

    /// <summary>
    /// The id a cell's copy badge carries (XD01-686: an order id is a <c>CopyableIdBadge</c>, never text), read from its
    /// tooltip <c>common.copyIdTooltip:{id}</c>.
    /// </summary>
    private static string? BadgeId(IElement cell) =>
        cell.QuerySelector(".entity-id-badge")?.GetAttribute("title") is { } title && title.StartsWith(CopyIdTooltip, StringComparison.Ordinal)
            ? title[CopyIdTooltip.Length..]
            : null;

    private static string Status(IRenderedComponent<DistribuidoraInspectionRecalculationPanel> cut, string selector) =>
        string.Join("\n", cut.FindAll(selector).Select(e => e.TextContent.Trim()));

    // ── Permission ────────────────────────────────────────────────────────────

    [Fact]
    public void WithoutLedgerManual_ShowsTheNoPermissionState_AndNeverReadsTheHistory()
    {
        var cut = RenderPanel();

        cut.Find(".empty-state").TextContent.Should().Be($"{Recalc}.noPermission");
        cut.FindAll("button").Select(b => b.TextContent.Trim()).Should().NotContain([$"{Recalc}.preview", $"{Recalc}.apply"]);
        _client.CorrectionPages.Should().BeEmpty();
        cut.Find("#distribuidora-lamp-detail-from").Should().NotBeNull("the requirement keeps its own gate, the page's");
    }

    [Fact]
    public void WithLedgerManual_OffersPreview_ApplyDisabledUntilAPreview_AndLoadsTheFirstHistoryPage()
    {
        var cut = RenderWithLedger();

        PreviewButton(cut).HasAttribute("disabled").Should().BeFalse();
        ApplyButton(cut).HasAttribute("disabled").Should().BeTrue();
        _client.CorrectionPages.Should().Equal((1, DistribuidoraInspectionRecalculationPanel.HistoryPageSize));
        cut.Markup.Should().Contain($"{Recalc}.historyEmpty");
    }

    // ── Preview and Apply ─────────────────────────────────────────────────────

    [Fact]
    public void Preview_RendersOneRowPerPosting_WithOutcomeErrorAndProvisionalBadge()
    {
        _client.Preview = () => Preview(
            "token-1", null,
            Item("fis-1", InspectionRecalculationOutcome.Applied, provisional: true),
            Item("ofi-2", InspectionRecalculationOutcome.Superseded),
            FailedItem("fis-3"));
        var cut = RenderWithLedger();

        PreviewButton(cut).Click();

        var rows = cut.FindAll("table")[0].QuerySelectorAll("tbody tr");
        rows.Should().HaveCount(3);
        rows[0].QuerySelector(".badge")!.TextContent.Should().Be($"{Recalc}.provisional");
        rows[0].QuerySelectorAll("td")[5].TextContent.Should().Be($"{Recalc}.outcome.Applied");
        rows[1].QuerySelector(".badge").Should().BeNull();
        rows[1].QuerySelectorAll("td")[5].TextContent.Should().Be($"{Recalc}.outcome.Superseded");
        rows[2].QuerySelectorAll("td")[1].TextContent.Should().Be("2026-04");
        rows[2].QuerySelectorAll("td")[3].TextContent.Should().Be("—");
        rows[2].QuerySelectorAll("td")[5].TextContent.Should().Be($"{Recalc}.itemError:MV 400 W is not in the chart");
        PreviewOrderIds(cut).Should().Equal("fis-1", "ofi-2", "fis-3");
        cut.Markup.Should().Contain($"{Recalc}.summary:3|1|1|0|1");
    }

    [Fact]
    public void Apply_IsDisabled_WhenThePreviewHasAnItemError()
    {
        _client.Preview = () => Preview("token-1", null, Item("fis-1"), FailedItem("fis-2"));
        var cut = RenderWithLedger();

        PreviewButton(cut).Click();

        ApplyButton(cut).HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void Apply_IsDisabled_WhenThePreviewHasABlockingError_WhichIsShown()
    {
        _client.Preview = () => Preview("token-1", InspectionRecalculationService.NoChart, Item("fis-1"));
        var cut = RenderWithLedger();

        PreviewButton(cut).Click();

        ApplyButton(cut).HasAttribute("disabled").Should().BeTrue();
        Status(cut, "[role=alert]").Should().Contain($"{Recalc}.blocked.no-chart");
    }

    [Fact]
    public void Apply_IsDisabled_WhenThePreviewHasNoPostings()
    {
        _client.Preview = () => Preview("token-1");
        var cut = RenderWithLedger();

        PreviewButton(cut).Click();

        ApplyButton(cut).HasAttribute("disabled").Should().BeTrue();
        cut.Markup.Should().Contain($"{Recalc}.noPostings");
    }

    [Fact]
    public void Apply_IsEnabled_ForAPreviewWithPostingsAndNoError()
    {
        _client.Preview = () => Preview("token-1", null, Item("fis-1"), Item("fis-2", InspectionRecalculationOutcome.Unchanged));
        var cut = RenderWithLedger();

        PreviewButton(cut).Click();

        ApplyButton(cut).HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public void Apply_Success_SendsThePreviewToken_ShowsTheAppliedCount_ClearsThePreview_AndReloadsTheHistory()
    {
        var applied = Item("fis-1");
        var unchanged = Item("fis-2", InspectionRecalculationOutcome.Unchanged);
        _client.Preview = () => Preview("token-1", null, applied, unchanged);
        _client.Apply = _ => new InspectionRecalculationRun(Guid.NewGuid(), _distribuidora.Id, DateTimeOffset.UnixEpoch, [applied, unchanged]);
        var cut = RenderWithLedger();
        PreviewButton(cut).Click();
        _client.Corrections = (_, _) => new PagedResult<FaturamentoPostingCorrection> { Items = [Correction("fis-1")], TotalCount = 1 };

        ApplyButton(cut).Click();

        _client.ApplyTokens.Should().Equal("token-1");
        Status(cut, "[role=status]").Should().Contain($"{Recalc}.applied:1");
        cut.Markup.Should().NotContain($"{Recalc}.summary");
        ApplyButton(cut).HasAttribute("disabled").Should().BeTrue("the applied preview is gone");
        _client.CorrectionPages.Should().HaveCount(2).And.EndWith((1, DistribuidoraInspectionRecalculationPanel.HistoryPageSize));
        cut.FindAll("table").Single().QuerySelectorAll("tbody tr").Should().ContainSingle()
            .Which.QuerySelectorAll("td")[1].Should().Match<IElement>(td => BadgeId(td) == "fis-1");
    }

    [Fact]
    public void Apply_Stale_ShowsTheStaleMessage_AndTheRefreshedPreview()
    {
        _client.Preview = () => Preview("token-then", null, Item("fis-1"));
        _client.Apply = _ => throw new InspectionRecalculationStaleException(Preview("token-now", null, Item("fis-1"), Item("fis-9")));
        var cut = RenderWithLedger();
        PreviewButton(cut).Click();

        ApplyButton(cut).Click();

        Status(cut, "[role=alert]").Should().Contain($"{Recalc}.stale");
        PreviewOrderIds(cut).Should().Equal("fis-1", "fis-9");
        ApplyButton(cut).HasAttribute("disabled").Should().BeFalse("the refreshed preview can be applied");

        _client.Apply = _ => new InspectionRecalculationRun(Guid.NewGuid(), _distribuidora.Id, DateTimeOffset.UnixEpoch, []);
        ApplyButton(cut).Click();

        _client.ApplyTokens.Should().Equal("token-then", "token-now");
    }

    [Fact]
    public void Apply_Blocked_ShowsTheErrorsMessage_AndThePreviewWithItsErrors()
    {
        _client.Preview = () => Preview("token-1", null, Item("fis-1"));
        _client.Apply = _ => throw new InspectionRecalculationBlockedException(Preview("token-2", null, FailedItem("fis-1")));
        var cut = RenderWithLedger();
        PreviewButton(cut).Click();

        ApplyButton(cut).Click();

        Status(cut, "[role=alert]").Should().Contain($"{Recalc}.errorsBlock");
        cut.Markup.Should().Contain($"{Recalc}.itemError:MV 400 W is not in the chart");
        ApplyButton(cut).HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void Apply_OtherFailure_ShowsTheError_AndKeepsThePreview()
    {
        _client.Preview = () => Preview("token-1", null, Item("fis-1"));
        _client.Apply = _ => throw new HttpRequestException("gateway down");
        var cut = RenderWithLedger();
        PreviewButton(cut).Click();

        ApplyButton(cut).Click();

        Status(cut, "[role=alert]").Should().Contain($"{Recalc}.error:gateway down");
        PreviewOrderIds(cut).Should().Equal("fis-1");
    }

    [Fact]
    public void Preview_Failure_ShowsTheError()
    {
        _client.Preview = () => throw new InvalidOperationException("not allowed");
        var cut = RenderWithLedger();

        PreviewButton(cut).Click();

        Status(cut, "[role=alert]").Should().Contain($"{Recalc}.error:not allowed");
        ApplyButton(cut).HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void CanApply_RequiresAPreviewWithPostingsAndNoError()
    {
        DistribuidoraInspectionRecalculationPanel.CanApply(null).Should().BeFalse();
        DistribuidoraInspectionRecalculationPanel.CanApply(Preview("t")).Should().BeFalse();
        DistribuidoraInspectionRecalculationPanel.CanApply(Preview("t", InspectionRecalculationService.TooManyPostings)).Should().BeFalse();
        DistribuidoraInspectionRecalculationPanel.CanApply(Preview("t", InspectionRecalculationService.NoChart, Item("fis-1"))).Should().BeFalse();
        DistribuidoraInspectionRecalculationPanel.CanApply(Preview("t", null, Item("fis-1"), FailedItem("fis-2"))).Should().BeFalse();
        DistribuidoraInspectionRecalculationPanel.CanApply(Preview("t", null, Item("fis-1"))).Should().BeTrue();
    }

    // ── Lamp detail required from ─────────────────────────────────────────────

    [Fact]
    public void RequiredFrom_ShowsTheDistribuidorasStoredValue()
    {
        var cut = RenderPanel();

        cut.Find("#distribuidora-lamp-detail-from").GetAttribute("value").Should().Be("2025-06");
    }

    [Fact]
    public void RequiredFrom_Save_SendsTheTrimmedCompetencia_AndConfirms()
    {
        var cut = RenderPanel();

        cut.Find("#distribuidora-lamp-detail-from").Change(" 2026-01 ");
        cut.Find("form").Submit();

        _client.RequiredFromWrites.Should().Equal("2026-01");
        Status(cut, "[role=status]").Should().Contain($"{Recalc}.lampDetailSaved");
        cut.Find("#distribuidora-lamp-detail-from").GetAttribute("value").Should().Be("2026-01");
    }

    [Fact]
    public void RequiredFrom_SaveBlank_ClearsIt()
    {
        var cut = RenderPanel();

        cut.Find("#distribuidora-lamp-detail-from").Change("   ");
        cut.Find("form").Submit();

        _client.RequiredFromWrites.Should().Equal([null]);
    }

    [Fact]
    public void RequiredFrom_Clear_SendsNull_AndEmptiesTheInput()
    {
        var cut = RenderPanel();

        Button(cut, $"{Recalc}.lampDetailClear").Click();

        _client.RequiredFromWrites.Should().Equal([null]);
        Status(cut, "[role=status]").Should().Contain($"{Recalc}.lampDetailSaved");
        cut.Find("#distribuidora-lamp-detail-from").GetAttribute("value").Should().BeNullOrEmpty();
    }

    [Theory]
    [InlineData("2026-13")]
    [InlineData("202601")]
    [InlineData("jan/26")]
    public void RequiredFrom_InvalidInput_ShowsTheInvalidMessage_WithoutSaving(string value)
    {
        var cut = RenderPanel();

        cut.Find("#distribuidora-lamp-detail-from").Change(value);
        cut.Find("form").Submit();

        _client.RequiredFromWrites.Should().BeEmpty();
        Status(cut, "[role=status]").Should().Contain($"{Recalc}.lampDetailInvalid");
    }

    [Fact]
    public void RequiredFrom_SaveFailure_ShowsTheSaveError()
    {
        _client.SetFailure = new InvalidOperationException("forbidden");
        var cut = RenderPanel();

        cut.Find("#distribuidora-lamp-detail-from").Change("2026-01");
        cut.Find("form").Submit();

        Status(cut, "[role=status]").Should().Contain("admin.ipBilling.distribuidoras.saveError:forbidden");
    }

    // ── History ───────────────────────────────────────────────────────────────

    [Fact]
    public void History_RendersTheCorrections_AndPagesThroughThem()
    {
        var pageSize = DistribuidoraInspectionRecalculationPanel.HistoryPageSize;
        _client.Corrections = (page, _) => new PagedResult<FaturamentoPostingCorrection>
        {
            Items = page == 1 ? [Correction("fis-1"), Correction("fis-2")] : [Correction("fis-30")],
            TotalCount = pageSize + 1,
        };
        var cut = RenderWithLedger();

        var firstPage = cut.FindAll("table").Single().QuerySelectorAll("tbody tr");
        firstPage.Select(r => BadgeId(r.QuerySelectorAll("td")[1])).Should().Equal("fis-1", "fis-2");
        firstPage[0].QuerySelectorAll("td")[0].TextContent.Should().Be("2026-12-14 10:30");
        firstPage[0].QuerySelectorAll("td")[6].TextContent.Should().Be($"{Recalc}.outcome.Applied");
        firstPage[0].QuerySelectorAll("td")[7].TextContent.Trim().Should().Be("ana");

        Button(cut, "assetsTable.next").Click();

        _client.CorrectionPages.Should().Equal((1, pageSize), (2, pageSize));
        cut.FindAll("table").Single().QuerySelectorAll("tbody tr")
            .Select(r => BadgeId(r.QuerySelectorAll("td")[1])).Should().Equal("fis-30");

        Button(cut, "assetsTable.previous").Click();

        _client.CorrectionPages.Should().EndWith((1, pageSize));
    }

    [Fact]
    public void History_PageLoadFailure_ShowsTheLoadError()
    {
        var pageSize = DistribuidoraInspectionRecalculationPanel.HistoryPageSize;
        _client.Corrections = (page, _) => page == 1
            ? new PagedResult<FaturamentoPostingCorrection> { Items = [Correction("fis-1")], TotalCount = pageSize + 1 }
            : throw new HttpRequestException("down");
        var cut = RenderWithLedger();

        Button(cut, "assetsTable.next").Click();

        Status(cut, "[role=alert]").Should().Contain("admin.ipBilling.distribuidoras.loadError:down");
    }

    [Fact]
    public void GuidOrderIdsAndRequesters_AreBadgesOrFallbacks_NeverRawText()
    {
        const string orderId = "9a8b7c6d-5e4f-4a3b-8c2d-1e0f9a8b7c6d";
        const string requester = "7f6e5d4c-3b2a-4190-8f7e-6d5c4b3a2918";
        var correction = Correction(orderId);
        correction.RequestedBy = requester;
        _client.Preview = () => Preview("token-1", null, Item(orderId));
        _client.Corrections = (_, _) => new PagedResult<FaturamentoPostingCorrection>
        {
            Items = [correction],
            TotalCount = 1,
        };
        var cut = RenderWithLedger();

        PreviewButton(cut).Click();

        PreviewOrderIds(cut).Should().Equal(orderId);
        var history = cut.FindAll("table")[1].QuerySelectorAll("tbody tr").Single().QuerySelectorAll("td");
        BadgeId(history[1]).Should().Be(orderId);
        history[7].VisibleText().Should().StartWith("common.unknownUser");
        BadgeId(history[7]).Should().Be(requester);
        cut.ShouldShowNoRawGuid();
    }

    // ── Translations ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("en")]
    [InlineData("pt")]
    [InlineData("es")]
    public void EveryRecalculationKey_IsTranslated(string language)
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "GeoAssets.sln"))) root = Path.GetDirectoryName(root);
        root.Should().NotBeNull("the repository root holds GeoAssets.sln");

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!, "apps", "GeoAssets.Shared", "wwwroot", "i18n", $"{language}.json")));

        string[] keys =
        [
            "lampDetailTitle", "lampDetailHint", "lampDetailRequiredFrom", "lampDetailSave", "lampDetailClear",
            "lampDetailInvalid", "lampDetailSaved", "title", "hint", "noPermission", "preview", "apply", "noPostings",
            "provisional", "summary", "itemError", "applied", "stale", "errorsBlock", "error", "historyTitle", "historyEmpty",
            "col.order", "col.competencia", "col.oldKwh", "col.newKwh", "col.difference", "col.outcome", "col.appliedAt",
            "col.requestedBy",
            $"blocked.{InspectionRecalculationService.NoChart}", $"blocked.{InspectionRecalculationService.TooManyPostings}",
            .. Enum.GetNames<InspectionRecalculationOutcome>().Select(o => $"outcome.{o}"),
        ];
        foreach (var key in keys)
        {
            document.RootElement.TryGetProperty($"{Recalc}.{key}", out var value).Should().BeTrue($"{language} lacks recalc.{key}");
            value.GetString().Should().NotBeNullOrWhiteSpace();
        }
    }
}
