using Bunit;
using FluentAssertions;
using GeoAssets.Shared.Components.Layout;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IndexPage = GeoAssets.Shared.Pages.Index;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-598 — the phone drawer's state in the shared layout: the top bar's toggle opens and closes the sidebar, and the
/// backdrop, the sidebar's close button and any navigation close it. Below the phone breakpoint the stylesheet makes the
/// sidebar off-canvas unless it carries <c>sidebar-open</c>; above it the state changes nothing.
/// </summary>
public sealed partial class MainLayoutCompositionTests
{
    private static IRenderedComponent<MainLayout> RenderLayout(BunitContext context)
    {
        var cut = context.Render<MainLayout>(parameters => parameters
            .Add(layout => layout.Body, builder =>
            {
                builder.OpenComponent<IndexPage>(0);
                builder.CloseComponent();
            }));
        cut.WaitForAssertion(() => cut.FindAll(".sidebar-scrollable *").Should().NotBeEmpty());
        return cut;
    }

    private static bool IsOpen(IRenderedComponent<MainLayout> cut) =>
        cut.Find(".sidebar").ClassList.Contains("sidebar-open", StringComparer.Ordinal);

    [Fact]
    public async Task PhoneDrawer_IsClosed_UntilTheTopBarToggleOpensIt_AndTheToggleClosesItAgain()
    {
        await using var context = NewMauiContext();
        var cut = RenderLayout(context);

        var toggle = cut.Find(".topbar-nav-toggle");
        toggle.GetAttribute("aria-controls").Should().Be(MainLayout.SidebarId);
        cut.Find(".sidebar").Id.Should().Be(MainLayout.SidebarId);
        IsOpen(cut).Should().BeFalse();
        toggle.GetAttribute("aria-expanded").Should().Be("false");
        cut.FindAll(".sidebar-backdrop").Should().BeEmpty();

        await cut.Find(".topbar-nav-toggle").ClickAsync(new MouseEventArgs());

        IsOpen(cut).Should().BeTrue();
        cut.Find(".topbar-nav-toggle").GetAttribute("aria-expanded").Should().Be("true");
        cut.FindAll(".sidebar-backdrop").Should().ContainSingle();

        await cut.Find(".topbar-nav-toggle").ClickAsync(new MouseEventArgs());

        IsOpen(cut).Should().BeFalse();
        cut.FindAll(".sidebar-backdrop").Should().BeEmpty();
    }

    [Theory]
    [InlineData(".sidebar-backdrop")]
    [InlineData(".sidebar-close")]
    public async Task PhoneDrawer_Closes_OnTheBackdropAndTheCloseButton(string closer)
    {
        await using var context = NewMauiContext();
        var cut = RenderLayout(context);
        await cut.Find(".topbar-nav-toggle").ClickAsync(new MouseEventArgs());

        await cut.Find(closer).ClickAsync(new MouseEventArgs());

        IsOpen(cut).Should().BeFalse();
        cut.Find(".topbar-nav-toggle").GetAttribute("aria-expanded").Should().Be("false");
    }

    [Fact]
    public async Task PhoneDrawer_Closes_AfterNavigating()
    {
        await using var context = NewMauiContext();
        var cut = RenderLayout(context);
        await cut.Find(".topbar-nav-toggle").ClickAsync(new MouseEventArgs());

        await cut.InvokeAsync(() => context.Services.GetRequiredService<NavigationManager>().NavigateTo("/service-orders"));

        cut.WaitForAssertion(() => IsOpen(cut).Should().BeFalse("a page reached from the drawer gets the screen"));
    }

    [Fact]
    public async Task PhoneDrawer_StaysOpen_WhenASidebarPanelOpens()
    {
        await using var context = NewMauiContext();
        var cut = RenderLayout(context);
        await cut.Find(".topbar-nav-toggle").ClickAsync(new MouseEventArgs());

        await cut.FindAll(".geo-nav button.geo-nav-toggle").First(b => b.TextContent.Contains("projects", StringComparison.Ordinal)).ClickAsync(new MouseEventArgs());

        IsOpen(cut).Should().BeTrue("a panel opens inside the sidebar, so the drawer must stay open to show it");
        cut.FindAll(".geo-nav-panel").Should().NotBeEmpty();
    }
}
