using GeoAssets.Shared.Services;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Shared;

/// <summary>
/// A compact monospace pill showing a short prefix of an identifier (<c>#a1b2c3d4</c>) that copies the whole
/// identifier on click (XD01-681): the full value only in the tooltip and the clipboard, never in the visible text;
/// the click never reaches the parent (a table row's own click); a copied state for 1.5 s, announced politely.
/// </summary>
public sealed partial class CopyableIdBadge
{
    /// <summary>How long the copied confirmation stays.</summary>
    public static readonly TimeSpan CopiedDuration = TimeSpan.FromMilliseconds(1500);

    private const int MinShortLength = 4;
    private const int MaxShortLength = 12;

    private bool _copied;
    private CancellationTokenSource? _revert;

    [Inject] private IClipboardService Clipboard { get; set; } = null!;
    [Inject] private TimeProvider Time { get; set; } = null!;

    /// <summary>The identifier to copy; nothing renders when it is blank.</summary>
    [Parameter] public string? Value { get; set; }

    [Parameter] public CopyableIdMode Mode { get; set; } = CopyableIdMode.Compact;

    /// <summary>How many leading characters are shown, kept within 4–12.</summary>
    [Parameter] public int ShortLength { get; set; } = 8;

    [Parameter] public string? Prefix { get; set; } = "#";

    /// <summary>The button's accessible name; <c>common.copyId</c> when not set.</summary>
    [Parameter] public string? AriaLabel { get; set; }

    private bool HasValue => !string.IsNullOrWhiteSpace(Value);

    private string ShortText
    {
        get
        {
            var value = Value!.Trim();
            var length = Math.Clamp(ShortLength, MinShortLength, MaxShortLength);
            return (Prefix ?? string.Empty) + (value.Length <= length ? value : value[..length]);
        }
    }

    private string CssClass =>
        "entity-id-badge"
        + (Mode == CopyableIdMode.IconOnly ? " entity-id-badge--icon-only" : string.Empty)
        + (_copied ? " entity-id-badge--copied" : string.Empty);

    private async Task CopyAsync()
    {
        if (!HasValue)
            return;

        CancelRevert();
        var revert = new CancellationTokenSource();
        _revert = revert;

        try
        {
            if (!await Clipboard.CopyTextAsync(Value!.Trim(), revert.Token))
            {
                _copied = false;
                return;
            }

            _copied = true;
            StateHasChanged();
            await Task.Delay(CopiedDuration, Time, revert.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _copied = false;
    }

    private void CancelRevert()
    {
        if (_revert is null)
            return;

        _revert.Cancel();
        _revert.Dispose();
        _revert = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            CancelRevert();
        base.Dispose(disposing);
    }
}
