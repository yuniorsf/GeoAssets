using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Pages;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.FieldWork;

/// <summary>XD01-645: the US catalog page — paged list, a new item, a newer version and a correction, and a refusal.</summary>
public sealed class UsCatalogPageTests : BunitContext
{
    private readonly FakeUsCatalogClient _client = new();

    public UsCatalogPageTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero)));
    }

    private IRenderedComponent<UsCatalog> RenderPage()
    {
        Services.AddSingleton<IUsCatalogClient>(_client);
        return Render<UsCatalog>();
    }

    [Fact]
    public void TheCatalog_IsListedOnePageAtATime()
    {
        for (var i = 0; i < UsCatalog.PageSize + 2; i++)
            _client.Entries.Add(FakeUsCatalogClient.Entry($"US-{i:000}"));

        var cut = RenderPage();
        cut.FindAll("[data-test=us-catalog-row]").Should().HaveCount(UsCatalog.PageSize);

        cut.FindAll("[data-test=pager] button")[1].Click();

        _client.Reads.Last().Should().Be((null, 2, UsCatalog.PageSize));
        cut.FindAll("[data-test=us-catalog-row]").Should().HaveCount(2);
    }

    [Fact]
    public void AFilter_ReadsTheFirstPageOfTheMatchingCodes()
    {
        _client.Entries.Add(FakeUsCatalogClient.Entry("US-EL-1"));
        _client.Entries.Add(FakeUsCatalogClient.Entry("US-SA-1"));
        var cut = RenderPage();

        cut.Find("#us-catalog-filter").Input("US-EL");
        cut.Find("[data-test=us-catalog-search]").Click();

        _client.Reads.Last().Should().Be(("US-EL", 1, UsCatalog.PageSize));
        cut.FindAll("[data-test=us-catalog-row]").Should().ContainSingle();
    }

    [Fact]
    public void ANewItem_IsSentEffectiveFromToday_AndListed()
    {
        var cut = RenderPage();

        cut.Find("[data-test=us-catalog-add]").Click();
        cut.Find("#us-item-code").Change("US-EL-014");
        cut.Find("#us-unit").Change("un");
        cut.Find("#us-base-factor").Change("2.5");
        cut.Find("#us-rate").Change("10");
        cut.Find(".us-catalog-save").Click();

        _client.Added.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            ItemCode = "US-EL-014", Unit = "un", BaseUsFactor = 2.5m, RegionalMultiplier = 1m, MonetaryConversionRate = 10m,
            EffectiveFrom = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc),
        });
        cut.Find("[data-test=us-catalog-notice]").TextContent.Should().Be("usCatalog.saved");
        cut.FindAll("[data-test=us-catalog-row]").Should().ContainSingle();
    }

    [Fact]
    public void AnInvalidItem_IsNotSent()
    {
        var cut = RenderPage();

        cut.Find("[data-test=us-catalog-add]").Click();
        cut.Find(".us-catalog-save").Click();

        _client.Added.Should().BeEmpty();
        cut.Find("[data-test=us-catalog-error]").Should().NotBeNull();
    }

    [Fact]
    public void AnOverlappingVersion_StaysInTheForm()
    {
        _client.Entries.Add(FakeUsCatalogClient.Entry("US-EL-014"));
        _client.NextOutcome = new UsCatalogWriteOutcome(UsCatalogWriteResult.VersionOverlap);
        var cut = RenderPage();

        cut.Find("[data-test=us-catalog-new-version]").Click();
        cut.Find("#us-item-code").GetAttribute("value").Should().Be("US-EL-014");
        cut.Find(".us-catalog-save").Click();

        cut.Find("[data-test=us-catalog-error]").TextContent.Should().Be("usCatalog.versionOverlap");
        cut.FindAll("[data-test=us-catalog-form]").Should().ContainSingle();
    }

    [Fact]
    public void AVersion_IsCorrectedInPlace()
    {
        var entry = FakeUsCatalogClient.Entry("US-EL-014");
        _client.Entries.Add(entry);
        var cut = RenderPage();

        cut.Find("[data-test=us-catalog-edit]").Click();
        cut.Find("#us-item-code").HasAttribute("disabled").Should().BeTrue("a correction keeps the item code");
        cut.Find("#us-base-factor").Change("3");
        cut.Find(".us-catalog-save").Click();

        _client.Edited.Should().ContainSingle().Which.Should().Be((entry.Id, new GeoAssets.FieldService.Contractors.UsCatalogEntryEdit("US-EL-014 work", "un", 3m, 1m, 10m)));
    }

    [Fact]
    public void WithoutTheClient_ThePageIsUnavailable()
    {
        Render<UsCatalog>().Find("[data-test=us-catalog-unavailable]").Should().NotBeNull();
    }
}
