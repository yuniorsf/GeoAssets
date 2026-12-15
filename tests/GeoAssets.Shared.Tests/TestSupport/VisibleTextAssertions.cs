using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Tests.TestSupport;

/// <summary>
/// XD01-684: what a person reads on a rendered component — its text nodes, never attribute values (<c>title</c>,
/// <c>aria-label</c>, <c>value</c>), nor the content of <c>script</c>/<c>style</c>/<c>template</c>, nor anything inside an
/// element marked <c>visually-hidden</c> (screen-reader-only text) — and the assertion that no raw 36-character GUID
/// reaches it.
/// </summary>
internal static partial class VisibleTextAssertions
{
    private static readonly string[] HiddenElements = ["SCRIPT", "STYLE", "TEMPLATE"];

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Guid36();

    /// <summary>The non-blank visible text nodes of <paramref name="cut"/>, trimmed, in document order.</summary>
    public static IReadOnlyList<string> VisibleTextNodes<TComponent>(this IRenderedComponent<TComponent> cut)
        where TComponent : IComponent
    {
        ArgumentNullException.ThrowIfNull(cut);
        var texts = new List<string>();
        foreach (var node in cut.Nodes)
            Collect(node, texts);
        return texts;
    }

    /// <summary>The non-blank visible text nodes under <paramref name="root"/>, trimmed, in document order.</summary>
    public static IReadOnlyList<string> VisibleTextNodes(this INode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var texts = new List<string>();
        Collect(root, texts);
        return texts;
    }

    /// <summary>The visible text of <paramref name="cut"/>, its text nodes joined by a space.</summary>
    public static string VisibleText<TComponent>(this IRenderedComponent<TComponent> cut)
        where TComponent : IComponent =>
        string.Join(' ', cut.VisibleTextNodes());

    /// <summary>The visible text under <paramref name="root"/>, its text nodes joined by a space.</summary>
    public static string VisibleText(this INode root) => string.Join(' ', root.VisibleTextNodes());

    /// <summary>Fails when any visible text node of <paramref name="cut"/> holds a raw 36-character GUID.</summary>
    public static void ShouldShowNoRawGuid<TComponent>(this IRenderedComponent<TComponent> cut, string because = "")
        where TComponent : IComponent
    {
        var offending = cut.VisibleTextNodes().Where(t => Guid36().IsMatch(t)).ToList();
        offending.Should().BeEmpty(
            "no raw GUID may reach the visible text (XD01-684){0}{1}",
            string.IsNullOrEmpty(because) ? string.Empty : ": ",
            because);
    }

    /// <summary>Fails when any visible text node under <paramref name="root"/> holds a raw 36-character GUID.</summary>
    public static void ShouldShowNoRawGuid(this INode root, string because = "")
    {
        var offending = root.VisibleTextNodes().Where(t => Guid36().IsMatch(t)).ToList();
        offending.Should().BeEmpty(
            "no raw GUID may reach the visible text (XD01-684){0}{1}",
            string.IsNullOrEmpty(because) ? string.Empty : ": ",
            because);
    }

    /// <summary>Whether <paramref name="text"/> holds a raw 36-character GUID.</summary>
    public static bool HasRawGuid(string? text) => text is not null && Guid36().IsMatch(text);

    /// <summary>
    /// The copy badges (<c>.entity-id-badge</c>) under <paramref name="root"/> whose tooltip (<c>title</c>) names
    /// <paramref name="id"/> — for a localizer that echoes format arguments (<c>ArgsKeyLocalizer</c>).
    /// </summary>
    public static IReadOnlyList<IElement> IdBadgesFor(this IParentNode root, string id)
    {
        ArgumentNullException.ThrowIfNull(root);
        return [.. root.QuerySelectorAll(".entity-id-badge")
            .Where(b => b.GetAttribute("title")?.Contains(id, StringComparison.OrdinalIgnoreCase) == true)];
    }

    /// <summary>Fails unless a copy badge under <paramref name="root"/> carries the whole <paramref name="id"/> in its tooltip.</summary>
    public static void ShouldHaveIdBadgeFor(this IParentNode root, string id, string because = "")
    {
        var titles = root.QuerySelectorAll(".entity-id-badge").Select(b => b.GetAttribute("title")).ToList();
        root.IdBadgesFor(id).Should().NotBeEmpty(
            "a .entity-id-badge titled with {0} is expected{1}{2} (badge titles: {3})",
            id,
            string.IsNullOrEmpty(because) ? string.Empty : ": ",
            because,
            string.Join(" | ", titles));
    }

    private static void Collect(INode node, List<string> texts)
    {
        if (node is IElement element && IsHidden(element)) return;

        if (node is IText text)
        {
            var value = text.Data.Trim();
            if (value.Length > 0) texts.Add(value);
            return;
        }

        foreach (var child in node.ChildNodes)
            Collect(child, texts);
    }

    private static bool IsHidden(IElement element) =>
        HiddenElements.Contains(element.TagName, StringComparer.OrdinalIgnoreCase)
        || element.ClassList.Contains("visually-hidden", StringComparer.Ordinal);
}
