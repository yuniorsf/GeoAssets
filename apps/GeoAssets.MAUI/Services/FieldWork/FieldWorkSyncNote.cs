using GeoAssets.Shared.Services.Offline;

namespace GeoAssets.MAUI.Services.FieldWork;

/// <summary>
/// What the field-work page says about the technician's last action after a sync (XD01-651, XD01-671): gone from the
/// queue = sent; still queued with the server's error = refused, with that error; still queued without one = waiting for
/// the network.
/// </summary>
internal static class FieldWorkSyncNote
{
    public const string Sent = "Sent to the server.";
    public const string Refused = "Not sent: the server refused it.";
    public const string Waiting = "Saved on this device; it will be sent when you are back online.";

    /// <summary>The note and the explanation (the server's refusal, else none) for <paramref name="queued"/> — the action
    /// as the queue holds it after the sync, <c>null</c> when it is no longer there.</summary>
    public static (string Note, string? Explanation) Of(LocalFieldWorkAction? queued) => queued switch
    {
        null => (Sent, null),
        { LastError: { } error } => (Refused, error),
        _ => (Waiting, null),
    };

    /// <summary>Whether the page still waits for a later sync to settle the action: still queued and not refused.</summary>
    public static bool IsWaiting(LocalFieldWorkAction? queued) => queued is { LastError: null };
}
