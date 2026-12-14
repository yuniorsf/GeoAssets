using System.Text.RegularExpressions;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Components.Shared;
using GeoAssets.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Shared;

/// <summary>
/// XD01-681 — <see cref="CopyableIdBadge"/>: a short, prefixed piece of the identifier (never the whole GUID) in a
/// button titled and named for copying, that copies the whole (trimmed) identifier, shows and announces a copied
/// state for 1.5 s on the injected clock, keeps its click from the parent, and renders nothing without a value.
/// </summary>
public sealed partial class CopyableIdBadgeTests : BunitContext
{
    private const string Id = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private sealed class ArgsLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => args.Length == 0 ? key : $"{key}:{string.Join('|', args)}";
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    /// <summary>A clipboard answering <see cref="Answer"/>, or — while <see cref="Hold"/> — a copy left pending until its token is cancelled.</summary>
    private sealed class FakeClipboard : IClipboardService
    {
        public List<string> Copied { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];
        public bool Answer { get; set; } = true;
        public bool Hold { get; set; }

        public Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken = default)
        {
            Copied.Add(text);
            Tokens.Add(cancellationToken);
            if (!Hold)
                return Task.FromResult(Answer);

            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => pending.TrySetCanceled(cancellationToken));
            return pending.Task;
        }
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Guid36();

    private readonly FakeClipboard _clipboard = new();
    private readonly FakeTimeProvider _time = new();

    public CopyableIdBadgeTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsLocalizer());
        Services.AddSingleton<IClipboardService>(_clipboard);
        Services.AddSingleton<TimeProvider>(_time);
    }

    private IRenderedComponent<CopyableIdBadge> RenderBadge(
        string? value = Id,
        CopyableIdMode mode = CopyableIdMode.Compact,
        int? shortLength = null,
        string? prefix = "#",
        string? ariaLabel = null) =>
        Render<CopyableIdBadge>(p =>
        {
            p.Add(c => c.Value, value).Add(c => c.Mode, mode).Add(c => c.Prefix, prefix).Add(c => c.AriaLabel, ariaLabel);
            if (shortLength is { } length)
                p.Add(c => c.ShortLength, length);
        });

    private static void ShouldBeCopied(IRenderedComponent<CopyableIdBadge> badge)
    {
        badge.Find("button").ClassList.Should().Contain("entity-id-badge--copied");
        badge.Find("[role='status']").TextContent.Should().Be("common.copied");
    }

    private static void ShouldNotBeCopied(IRenderedComponent<CopyableIdBadge> badge)
    {
        badge.Find("button").ClassList.Should().NotContain("entity-id-badge--copied");
        badge.Find("[role='status']").TextContent.Should().BeEmpty();
    }

    // ── Rendering ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WithoutAValue_RendersNothing(string? value)
    {
        RenderBadge(value).Markup.Trim().Should().BeEmpty();
    }

    [Fact]
    public void Short_ShowsThePrefixAndTheFirstEightCharacters_ByDefault()
    {
        var badge = Render<CopyableIdBadge>(p => p.Add(c => c.Value, Id));

        badge.Find(".entity-id-badge-text").TextContent.Should().Be("#3f2504e0");
        badge.Find("button").ClassList.Should().BeEquivalentTo("entity-id-badge");
        badge.Find("button").GetAttribute("type").Should().Be("button");
        badge.Find("svg.entity-id-badge-icon").GetAttribute("aria-hidden").Should().Be("true");
    }

    [Theory]
    [InlineData(2, "#3f25")]
    [InlineData(4, "#3f25")]
    [InlineData(6, "#3f2504")]
    [InlineData(12, "#3f2504e0-4f8")]
    [InlineData(40, "#3f2504e0-4f8")]
    public void Short_KeepsTheLengthWithinFourToTwelve(int shortLength, string expected)
    {
        RenderBadge(shortLength: shortLength).Find(".entity-id-badge-text").TextContent.Should().Be(expected);
    }

    [Theory]
    [InlineData("abc", "#abc")]
    [InlineData("abcdefgh", "#abcdefgh")]
    [InlineData("  abcdefghij  ", "#abcdefgh")]
    public void Short_OfAShortOrPaddedValue_ShowsItTrimmed_UpToTheLength(string value, string expected)
    {
        RenderBadge(value).Find(".entity-id-badge-text").TextContent.Should().Be(expected);
    }

    [Theory]
    [InlineData(null, "3f2504e0")]
    [InlineData("", "3f2504e0")]
    [InlineData("ID ", "ID 3f2504e0")]
    public void Short_ShowsAnyPrefix_OrNone(string? prefix, string expected)
    {
        RenderBadge(prefix: prefix).Find(".entity-id-badge-text").TextContent.Should().Be(expected);
    }

    [Fact]
    public void IconOnly_ShowsNoText_OnlyTheIcon()
    {
        var badge = RenderBadge(mode: CopyableIdMode.IconOnly);

        badge.FindAll(".entity-id-badge-text").Should().BeEmpty();
        badge.Find("button").ClassList.Should().BeEquivalentTo("entity-id-badge", "entity-id-badge--icon-only");
        badge.FindAll("svg.entity-id-badge-icon").Should().ContainSingle();
    }

    [Fact]
    public void TheWholeIdentifier_IsOnlyInTheTooltip_NeverInTheVisibleText()
    {
        var badge = RenderBadge($"  {Id} ");
        var host = badge.Find(".entity-id-badge-host");

        badge.Find("button").GetAttribute("title").Should().Be($"common.copyIdTooltip:{Id}");
        Guid36().IsMatch(host.TextContent).Should().BeFalse();
        host.TextContent.Should().NotContain(Id);
    }

    [Fact]
    public void TheAccessibleName_IsCopyId_UnlessGiven()
    {
        RenderBadge().Find("button").GetAttribute("aria-label").Should().Be("common.copyId");
        RenderBadge(ariaLabel: "Copy the order's ID").Find("button").GetAttribute("aria-label").Should().Be("Copy the order's ID");
    }

    [Fact]
    public void TheLiveRegion_IsPolite_AndEmptyUntilACopy()
    {
        var status = RenderBadge().Find(".entity-id-badge-host > span[role='status']");

        status.GetAttribute("aria-live").Should().Be("polite");
        status.ClassList.Should().Contain("visually-hidden");
        status.TextContent.Should().BeEmpty();
    }

    // ── Click ────────────────────────────────────────────────────────────────

    [Fact]
    public void Click_CopiesTheWholeTrimmedIdentifier_AndShowsTheCopiedState()
    {
        var badge = RenderBadge($" {Id}  ");
        var copyIcon = badge.Find("svg.entity-id-badge-icon").InnerHtml;

        badge.Find("button").Click();

        _clipboard.Copied.Should().Equal(Id);
        ShouldBeCopied(badge);
        badge.Find("svg.entity-id-badge-icon").InnerHtml.Should().NotBe(copyIcon, "the check icon replaces the copy icon");
        Guid36().IsMatch(badge.Find(".entity-id-badge-host").TextContent).Should().BeFalse();
    }

    [Fact]
    public void Click_InIconOnlyMode_KeepsItsModeClassWhileCopied()
    {
        var badge = RenderBadge(mode: CopyableIdMode.IconOnly);

        badge.Find("button").Click();

        badge.Find("button").ClassList.Should().BeEquivalentTo("entity-id-badge", "entity-id-badge--icon-only", "entity-id-badge--copied");
    }

    [Fact]
    public void TheCopiedState_LastsOneAndAHalfSeconds_OnTheInjectedClock()
    {
        var badge = RenderBadge();
        var copyIcon = badge.Find("svg.entity-id-badge-icon").InnerHtml;
        badge.Find("button").Click();

        _time.Advance(TimeSpan.FromMilliseconds(1499));
        ShouldBeCopied(badge);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        badge.WaitForAssertion(() => ShouldNotBeCopied(badge));
        badge.Find("svg.entity-id-badge-icon").InnerHtml.Should().Be(copyIcon);
        CopyableIdBadge.CopiedDuration.Should().Be(TimeSpan.FromMilliseconds(1500));
    }

    [Fact]
    public void AFailedCopy_ShowsNoCopiedState()
    {
        _clipboard.Answer = false;
        var badge = RenderBadge();

        badge.Find("button").Click();

        _clipboard.Copied.Should().Equal(Id);
        badge.WaitForAssertion(() => ShouldNotBeCopied(badge));
    }

    [Fact]
    public void AFailedCopy_AfterASuccessfulOne_ClearsTheCopiedState()
    {
        var badge = RenderBadge();
        badge.Find("button").Click();
        ShouldBeCopied(badge);

        _clipboard.Answer = false;
        badge.Find("button").Click();

        badge.WaitForAssertion(() => ShouldNotBeCopied(badge));
        _clipboard.Tokens[0].IsCancellationRequested.Should().BeTrue("the second click cancels the first copy's revert");
    }

    [Fact]
    public void ASecondClick_RestartsTheOneAndAHalfSeconds()
    {
        var badge = RenderBadge();
        badge.Find("button").Click();
        _time.Advance(TimeSpan.FromMilliseconds(1000));

        badge.Find("button").Click();
        _time.Advance(TimeSpan.FromMilliseconds(1000));

        ShouldBeCopied(badge);
        _clipboard.Copied.Should().Equal(Id, Id);
        _clipboard.Tokens[0].IsCancellationRequested.Should().BeTrue();
        _clipboard.Tokens[1].IsCancellationRequested.Should().BeFalse();

        _time.Advance(TimeSpan.FromMilliseconds(500));
        badge.WaitForAssertion(() => ShouldNotBeCopied(badge));
    }

    [Fact]
    public void ASecondClick_WhileTheFirstCopyIsPending_CancelsIt()
    {
        _clipboard.Hold = true;
        var badge = RenderBadge();
        badge.Find("button").Click();

        _clipboard.Hold = false;
        badge.Find("button").Click();

        _clipboard.Tokens[0].IsCancellationRequested.Should().BeTrue();
        badge.WaitForAssertion(() => ShouldBeCopied(badge));
    }

    [Fact]
    public async Task Disposing_CancelsThePendingRevert()
    {
        var badge = RenderBadge();
        var click = badge.Find("button").ClickAsync(new MouseEventArgs());
        ShouldBeCopied(badge);
        click.IsCompleted.Should().BeFalse("the handler waits out the copied state");

        await DisposeComponentsAsync();

        await click.WaitAsync(TimeSpan.FromSeconds(5));
        _clipboard.Tokens.Should().ContainSingle().Which.IsCancellationRequested.Should().BeTrue();
        var advance = () => _time.Advance(CopyableIdBadge.CopiedDuration);
        advance.Should().NotThrow();
    }

    [Fact]
    public async Task Disposing_WhileTheCopyIsPending_CancelsIt()
    {
        _clipboard.Hold = true;
        var badge = RenderBadge();
        var click = badge.Find("button").ClickAsync(new MouseEventArgs());

        await DisposeComponentsAsync();

        await click.WaitAsync(TimeSpan.FromSeconds(5));
        _clipboard.Tokens.Should().ContainSingle().Which.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task Disposing_WithoutACopy_IsQuiet()
    {
        RenderBadge();

        var dispose = DisposeComponentsAsync;

        await dispose.Should().NotThrowAsync();
        _clipboard.Copied.Should().BeEmpty();
    }

    // ── The click stays in the badge ─────────────────────────────────────────

    [Fact]
    public void TheClick_StopsPropagation()
    {
        RenderBadge().Find("button").HasAttribute("blazor:onclick:stopPropagation").Should().BeTrue();
    }

    [Fact]
    public void TheClick_NeverReachesTheParentsOwnClick()
    {
        var parentClicks = 0;
        var row = Render(b =>
        {
            b.OpenElement(0, "div");
            b.AddAttribute(1, "class", "row");
            b.AddAttribute(2, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, () => parentClicks++));
            b.OpenElement(3, "span");
            b.AddAttribute(4, "class", "cell");
            b.AddContent(5, "Pole 12");
            b.CloseElement();
            b.OpenComponent<CopyableIdBadge>(6);
            b.AddComponentParameter(7, nameof(CopyableIdBadge.Value), Id);
            b.CloseComponent();
            b.CloseElement();
        });

        row.Find(".cell").Click();
        parentClicks.Should().Be(1, "a click elsewhere in the row bubbles to it");

        row.Find(".entity-id-badge").Click();

        parentClicks.Should().Be(1);
        _clipboard.Copied.Should().Equal(Id);
    }
}
