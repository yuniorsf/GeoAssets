using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Navigation;
using GeoAssets.Core.Theming;
using GeoAssets.Shared.Components.Layout;
using GeoAssets.Shared.Services.LayerLegend;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Layout;

/// <summary>
/// XD01-506 — <see cref="TopBar"/>'s save status: an "Unsaved" badge for a dirty Project, "Autosaved HH:mm" in the
/// <see cref="TimeProvider"/>'s local time zone, "Autosave failed" with a Retry that saves now, and — with no Project open but
/// a session-only layer scope — a badge opening the Projects panel.
/// </summary>
public sealed class TopBarStatusTests : BunitContext
{
    private static readonly TimeZoneInfo Bahia = TimeZoneInfo.CreateCustomTimeZone("test-bahia", TimeSpan.FromHours(-3), "Bahia", "Bahia");

    private readonly FakeTopBarSession _session = new();
    private readonly FakeAutosave _autosave = new();
    private readonly SidebarPanelState _panels = new();

    private sealed class ArgsLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => args.Length == 0 ? key : $"{key}:{string.Join('|', args)}";
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    private sealed class FakeTheme : IThemeService
    {
        public ThemeMode Mode => ThemeMode.System;
        public string ResolvedTheme => "dark";
        public Task SetModeAsync(ThemeMode mode) => Task.CompletedTask;
        public event EventHandler ThemeChanged { add { } remove { } }
    }

    private sealed class FakeAutosave : IProjectAutosaveService
    {
        public bool Enabled => true;
        public int IntervalMinutes => 5;
        public event EventHandler<Exception>? AutosaveFailed;
        public event EventHandler<DateTimeOffset>? AutosaveSucceeded;
        public bool HasSubscribers => AutosaveFailed is not null || AutosaveSucceeded is not null;
        public void Succeed(DateTimeOffset at) => AutosaveSucceeded?.Invoke(this, at);
        public void Fail(string reason) => AutosaveFailed?.Invoke(this, new InvalidOperationException(reason));
        public Task InitAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SetEnabledAsync(bool enabled, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetIntervalMinutesAsync(int intervalMinutes, CancellationToken ct = default) => Task.CompletedTask;
    }

    public TopBarStatusTests()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        clock.SetLocalTimeZone(Bahia);
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsLocalizer());
        Services.AddSingleton<IThemeService>(new FakeTheme());
        Services.AddSingleton<IProjectSessionService>(_session);
        Services.AddSingleton<IProjectAutosaveService>(_autosave);
        Services.AddSingleton(_panels);
        Services.AddSingleton<LayerScopeWorkspace>();
        Services.AddSingleton<TimeProvider>(clock);
    }

    private LayerScopeWorkspace Workspace => Services.GetRequiredService<LayerScopeWorkspace>();

    private static Project AProject() => new() { Id = Guid.NewGuid(), Kind = ProjectKind.General, Name = "Rede" };

    private IRenderedComponent<TopBar> RenderBar() => Render<TopBar>(p => p.Add(t => t.UserDisplayName, "Ana"));

    private static IReadOnlyList<string> StatusTexts(IRenderedComponent<TopBar> bar) =>
        [.. bar.Find(".topbar-status").Children.Select(c => c.TextContent.Trim())];

    [Fact]
    public void NoProject_NoScope_ShowsNoStatus()
    {
        var bar = RenderBar();

        var status = bar.Find(".topbar-status");
        status.GetAttribute("role").Should().Be("status");
        status.GetAttribute("aria-live").Should().Be("polite");
        status.Children.Should().BeEmpty();
    }

    [Fact]
    public void ADirtyProject_ShowsTheUnsavedBadge_UntilClean()
    {
        _session.Open(AProject());
        var bar = RenderBar();
        bar.FindAll(".topbar-status-unsaved").Should().BeEmpty();

        _session.MarkDirty();
        bar.WaitForAssertion(() => bar.Find(".topbar-status-unsaved").TextContent.Should().Be("● projects.unsavedChanges"));

        _session.MarkDirty(false);
        bar.WaitForAssertion(() => bar.FindAll(".topbar-status-unsaved").Should().BeEmpty());
    }

    [Fact]
    public void AnAutosave_ShowsItsTime_InTheClocksLocalZone()
    {
        _session.Open(AProject());
        var bar = RenderBar();

        _autosave.Succeed(new DateTimeOffset(2026, 12, 1, 14, 30, 0, TimeSpan.Zero));

        bar.WaitForAssertion(() => bar.Find(".topbar-status-text").TextContent.Should().Be("autosave.succeededAt:11:30"));
    }

    [Fact]
    public void AnAutosave_WithNoProjectOpen_ShowsNothing()
    {
        var bar = RenderBar();

        _autosave.Succeed(new DateTimeOffset(2026, 12, 1, 14, 30, 0, TimeSpan.Zero));
        _autosave.Fail("disk full");

        bar.WaitForAssertion(() => bar.Find(".topbar-status").Children.Should().BeEmpty());
    }

    [Fact]
    public void AFailedAutosave_ShowsAWarningWithItsReason_AndRetry()
    {
        _session.Open(AProject());
        var bar = RenderBar();

        _autosave.Fail("disk full");

        bar.WaitForAssertion(() => bar.FindAll(".topbar-status-warning").Should().ContainSingle());
        var warning = bar.Find(".topbar-status-warning");
        warning.TextContent.Should().Be("⚠ autosave.failedShort");
        warning.GetAttribute("title").Should().Be("autosave.failed:disk full");
        bar.Find(".topbar-status-retry").TextContent.Should().Be("autosave.retry");
    }

    [Fact]
    public void Retry_SavesNow_AndASuccessClearsTheWarning()
    {
        _session.Open(AProject());
        var bar = RenderBar();
        _autosave.Fail("disk full");
        bar.WaitForAssertion(() => bar.FindAll(".topbar-status-retry").Should().ContainSingle());

        bar.Find(".topbar-status-retry").Click();

        _session.SaveCalls.Should().Be(1);
        bar.WaitForAssertion(() => bar.FindAll(".topbar-status-warning").Should().BeEmpty());
    }

    [Fact]
    public void Retry_AFailedSave_KeepsTheWarning_WithTheNewReason()
    {
        _session.Open(AProject());
        _session.Save = () => Task.FromException(new InvalidOperationException("still offline"));
        var bar = RenderBar();
        _autosave.Fail("disk full");
        bar.WaitForAssertion(() => bar.FindAll(".topbar-status-retry").Should().ContainSingle());

        bar.Find(".topbar-status-retry").Click();

        bar.WaitForAssertion(() =>
            bar.Find(".topbar-status-warning").GetAttribute("title").Should().Be("autosave.failed:still offline"));
        bar.Find(".topbar-status-retry").HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public void Retry_IsDisabledWhileSaving()
    {
        _session.Open(AProject());
        var pending = new TaskCompletionSource();
        _session.Save = () => pending.Task;
        var bar = RenderBar();
        _autosave.Fail("disk full");
        bar.WaitForAssertion(() => bar.FindAll(".topbar-status-retry").Should().ContainSingle());

        bar.Find(".topbar-status-retry").Click();

        bar.Find(".topbar-status-retry").HasAttribute("disabled").Should().BeTrue();
        pending.SetResult();
        bar.WaitForAssertion(() => bar.FindAll(".topbar-status-retry").Should().BeEmpty());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASaveOrALaterAutosave_ClearsTheWarning(bool bySave)
    {
        _session.Open(AProject());
        var bar = RenderBar();
        _autosave.Fail("disk full");
        bar.WaitForAssertion(() => bar.FindAll(".topbar-status-warning").Should().ContainSingle());

        if (bySave) _session.RaiseSaved();
        else _autosave.Succeed(new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero));

        bar.WaitForAssertion(() => bar.FindAll(".topbar-status-warning").Should().BeEmpty());
    }

    [Fact]
    public void ASessionOnlyScope_WithNoProject_ShowsABadgeOpeningProjects()
    {
        var bar = RenderBar();
        bar.FindAll(".topbar-status-ephemeral").Should().BeEmpty();

        Workspace.Apply(new ProjectLayerScope());

        bar.WaitForAssertion(() => bar.FindAll(".topbar-status-ephemeral").Should().ContainSingle());
        var badge = bar.Find(".topbar-status-ephemeral");
        badge.TextContent.Trim().Should().Be("topbar.ephemeralLayers");
        badge.GetAttribute("title").Should().Be("map.legend.ephemeral");

        badge.Click();

        _panels.OpenPanelId.Should().Be("projects");
    }

    [Fact]
    public void ASessionOnlyScope_IsNotShown_OnceAProjectOpens()
    {
        Workspace.Apply(new ProjectLayerScope());
        var bar = RenderBar();
        bar.FindAll(".topbar-status-ephemeral").Should().ContainSingle();

        _session.Open(AProject());

        bar.WaitForAssertion(() => bar.FindAll(".topbar-status-ephemeral").Should().BeEmpty());
        StatusTexts(bar).Should().BeEmpty();
    }

    [Fact]
    public async Task Disposing_Unsubscribes()
    {
        RenderBar();

        await DisposeComponentsAsync();

        _autosave.HasSubscribers.Should().BeFalse();
    }
}
