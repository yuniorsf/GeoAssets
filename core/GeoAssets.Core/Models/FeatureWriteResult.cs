namespace GeoAssets.Core.Models;

/// <summary>
/// The answer to a confirmed feature write (XD01-494, <see cref="Interfaces.IConfirmedFeatureWriter"/>): whether the
/// server accepted it, and when not, why — the local copy has then been rolled back.
/// </summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="StatusCode">The server's HTTP status; null when nothing was sent or nothing came back.</param>
/// <param name="Reason">The server's or the entry's explanation, for the user; null on success.</param>
public sealed record FeatureWriteResult(FeatureWriteOutcome Outcome, int? StatusCode = null, string? Reason = null)
{
    /// <summary>Accepted.</summary>
    public static FeatureWriteResult Success { get; } = new(FeatureWriteOutcome.Succeeded);

    /// <summary>Whether the server accepted the write.</summary>
    public bool Succeeded => Outcome == FeatureWriteOutcome.Succeeded;
}
