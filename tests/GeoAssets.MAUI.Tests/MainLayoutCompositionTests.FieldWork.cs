using Bunit;
using FluentAssertions;
using GeoAssets.Core.Navigation;
using GeoAssets.Shared.Services.FieldWork;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>XD01-642: "Field work" is in the app's left nav, so a technician reaches the field-work pages by a tap.</summary>
public sealed partial class MainLayoutCompositionTests
{
    [Fact]
    public async Task FieldWork_IsAPageOfTheAppsNavigation_LinkingToTheOrderList()
    {
        await using var context = NewMauiContext();

        var item = context.Services.GetRequiredService<MenuRegistry>().All.OfType<MenuPageItem>()
            .Should().ContainSingle(i => i.Id == "field-work").Subject;

        item.RouteHref.Should().Be(FieldWorkRoutes.Orders);
        item.LabelKey.Should().Be("fieldWork.title");
    }

    [Fact]
    public async Task FieldWork_IsALinkInTheRenderedSidebar()
    {
        await using var context = NewMauiContext();

        var cut = RenderLayout(context);

        cut.FindAll(".sidebar a[href]").Select(a => a.GetAttribute("href"))
            .Should().Contain(href => href != null && href.TrimStart('/') == "field-work");
    }
}
