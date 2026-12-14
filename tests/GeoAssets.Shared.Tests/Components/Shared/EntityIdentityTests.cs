using System.Text.Json;
using System.Text.RegularExpressions;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Components.Shared;
using GeoAssets.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Shared;

/// <summary>
/// XD01-681 — <see cref="EntityIdentity"/>: the human label first, then the identifier as a <see cref="CopyableIdBadge"/>;
/// a missing label, or one that is itself a raw identifier, shows the muted fallback ("—" by default) instead, so no raw
/// GUID reaches the visible text; the secondary text only when given; the badge only when asked for and there is an id.
/// </summary>
public sealed partial class EntityIdentityTests : BunitContext
{
    private const string Id = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string OtherGuid = "9b2e6c1a-0d4f-4b8e-a1c3-5f7e9d2b4a60";

    private sealed class ArgsLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => args.Length == 0 ? key : $"{key}:{string.Join('|', args)}";
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    private sealed class NoClipboard : IClipboardService
    {
        public Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex RawGuid();

    public EntityIdentityTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsLocalizer());
        Services.AddSingleton<IClipboardService>(new NoClipboard());
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
    }

    private IRenderedComponent<EntityIdentity> RenderIdentity(
        string? label,
        string? id = Id,
        string? fallback = "common.unknownUser",
        string? secondary = null,
        bool? showId = null,
        CopyableIdMode? idMode = null) =>
        Render<EntityIdentity>(p =>
        {
            p.Add(c => c.Label, label).Add(c => c.Id, id).Add(c => c.Fallback, fallback).Add(c => c.SecondaryText, secondary);
            if (showId is { } show)
                p.Add(c => c.ShowId, show);
            if (idMode is { } mode)
                p.Add(c => c.IdMode, mode);
        });

    private static string[] ChildClasses(IRenderedComponent<EntityIdentity> identity) =>
        identity.Find(".entity-identity").Children.Select(c => c.ClassName ?? string.Empty).ToArray();

    // ── Label first, then the badge ──────────────────────────────────────────

    [Fact]
    public void ALabel_ComesFirst_ThenTheCompactBadge()
    {
        var identity = RenderIdentity("Ana Souza");

        ChildClasses(identity).Should().Equal("entity-identity-label", "entity-id-badge-host");
        identity.Find(".entity-identity-label").TextContent.Should().Be("Ana Souza");
        identity.FindAll(".entity-identity-fallback").Should().BeEmpty();
        identity.Find(".entity-id-badge-text").TextContent.Should().Be("#3f2504e0");
        identity.Find(".entity-id-badge").GetAttribute("title").Should().Be($"common.copyIdTooltip:{Id}");
    }

    [Fact]
    public void ALabel_WithoutAnId_IsShownAlone()
    {
        var identity = RenderIdentity("Ana Souza", id: null);

        ChildClasses(identity).Should().Equal("entity-identity-label");
    }

    // ── The fallback ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoLabel_ShowsTheFallback(string? label)
    {
        var identity = RenderIdentity(label);

        ChildClasses(identity).Should().Equal("entity-identity-fallback", "entity-id-badge-host");
        identity.Find(".entity-identity-fallback").TextContent.Should().Be("common.unknownUser");
        identity.FindAll(".entity-identity-label").Should().BeEmpty();
    }

    [Theory]
    [InlineData(Id)]
    [InlineData("3F2504E0-4F89-11D3-9A0C-0305E82C3301")]
    [InlineData(OtherGuid)]
    [InlineData("9b2e6c1a0d4f4b8ea1c35f7e9d2b4a60")]
    [InlineData("{9b2e6c1a-0d4f-4b8e-a1c3-5f7e9d2b4a60}")]
    public void ALabelThatIsARawGuid_ShowsTheFallback(string label)
    {
        var identity = RenderIdentity(label);

        identity.FindAll(".entity-identity-label").Should().BeEmpty();
        identity.Find(".entity-identity-fallback").TextContent.Should().Be("common.unknownUser");
        RawGuid().IsMatch(identity.Find(".entity-identity").TextContent).Should().BeFalse();
    }

    [Theory]
    [InlineData("user-42", "user-42")]
    [InlineData("USER-42", "user-42")]
    [InlineData(" user-42 ", "user-42")]
    [InlineData("user-42", "  USER-42")]
    public void ALabelEqualToTheId_IgnoringCaseAndPadding_ShowsTheFallback(string label, string id)
    {
        var identity = RenderIdentity(label, id: id);

        identity.FindAll(".entity-identity-label").Should().BeEmpty();
        identity.Find(".entity-identity-fallback").TextContent.Should().Be("common.unknownUser");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void WithoutAFallback_ShowsADash(string? fallback)
    {
        RenderIdentity(null, fallback: fallback).Find(".entity-identity-fallback").TextContent.Should().Be("—");
    }

    // ── Secondary text ───────────────────────────────────────────────────────

    [Fact]
    public void SecondaryText_SitsBetweenTheLabelAndTheBadge()
    {
        var identity = RenderIdentity("Pole 12", secondary: "PST-0012");

        ChildClasses(identity).Should().Equal("entity-identity-label", "entity-identity-secondary", "entity-id-badge-host");
        identity.Find(".entity-identity-secondary").TextContent.Should().Be("PST-0012");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoSecondaryText_RendersNoSecondarySpan(string? secondary)
    {
        RenderIdentity("Pole 12", secondary: secondary).FindAll(".entity-identity-secondary").Should().BeEmpty();
    }

    // ── The badge ────────────────────────────────────────────────────────────

    [Fact]
    public void ShowIdFalse_HidesTheBadge()
    {
        var identity = RenderIdentity("Ana Souza", showId: false);

        ChildClasses(identity).Should().Equal("entity-identity-label");
        identity.FindAll(".entity-id-badge").Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ABlankId_RendersNoBadge(string? id)
    {
        RenderIdentity("Ana Souza", id: id, showId: true).FindAll(".entity-id-badge-host").Should().BeEmpty();
    }

    [Fact]
    public void IconOnly_PassesThroughToTheBadge()
    {
        var identity = RenderIdentity("Ana Souza", idMode: CopyableIdMode.IconOnly);

        identity.FindAll(".entity-id-badge-text").Should().BeEmpty();
        identity.Find(".entity-id-badge").ClassList.Should().Contain("entity-id-badge--icon-only");
    }

    [Fact]
    public void TheBadge_IsCompactByDefault()
    {
        var identity = Render<EntityIdentity>(p => p.Add(c => c.Label, "Ana Souza").Add(c => c.Id, Id));

        identity.Find(".entity-id-badge").ClassList.Should().NotContain("entity-id-badge--icon-only");
        identity.Find(".entity-id-badge-text").TextContent.Should().Be("#3f2504e0");
        identity.Instance.ShowId.Should().BeTrue();
        identity.Instance.IdMode.Should().Be(CopyableIdMode.Compact);
    }

    [Theory]
    [InlineData("Ana Souza", null)]
    [InlineData(null, null)]
    [InlineData(Id, null)]
    [InlineData(OtherGuid, "Distribuidora")]
    public void NoRawGuid_EverReachesTheVisibleText(string? label, string? secondary)
    {
        var identity = RenderIdentity(label, secondary: secondary);

        RawGuid().IsMatch(identity.Find(".entity-identity").TextContent).Should().BeFalse();
    }

    // ── i18n ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("pt")]
    public void EveryIdentityKey_IsTranslated(string language)
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "GeoAssets.sln"))) root = Path.GetDirectoryName(root);
        root.Should().NotBeNull("the repository root holds GeoAssets.sln");

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!, "apps", "GeoAssets.Shared", "wwwroot", "i18n", $"{language}.json")));

        foreach (var key in new[]
                 {
                     "copyId", "copied", "copyIdTooltip", "unknownUser", "unknownOrganization", "unnamedAsset", "unknownMunicipio", "otherOrganization",
                 })
        {
            document.RootElement.TryGetProperty($"common.{key}", out var value).Should().BeTrue($"{language} lacks common.{key}");
            value.GetString().Should().NotBeNullOrWhiteSpace();
        }

        document.RootElement.GetProperty("common.copyIdTooltip").GetString().Should().Contain("{0}");
    }
}
