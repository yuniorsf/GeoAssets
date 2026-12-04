using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;

namespace GeoAssets.Provider.Rest;

/// <summary>
/// Confirmed single-feature writes, reads by id and a silo's write access (XD01-494).
/// <list type="bullet">
///   <item><b>Write access.</b> A silo's entry reads <c>GET features/write-access</c> (XD01-493) when it connects; anything
///   but a 200 is <see cref="SiloFeatureWriteAccess.None"/>. It decides whether the entry edits at all
///   (<see cref="RenderCapabilities"/>) and which writes it sends: a create or update needs <c>Edit</c> covering the
///   feature's <c>scopeId</c>, a delete <c>Delete</c> covering it (or any delete grant when the feature is not known here).
///   A write it may not make is not sent (<see cref="FeatureWriteOutcome.NotAllowed"/>).</item>
///   <item><b>Confirmed writes.</b> Applied to the local copy at once (raising the feature events the map follows), sent,
///   and — when the server answers anything but 2xx, or can't be reached — rolled back to the last version the server
///   confirmed (read by id or written here), else to the local version at the time of the write; a create is withdrawn.
///   Either entry's synchronous writes — a silo's (XD01-494) and the kernel's (XD01-548) — run the same way in the
///   background and report a refusal through <see cref="WriteRejected"/>. The rollback and its events run on the
///   caller's context. A silo's feature drawn only from its tiles is read by id before it is deleted, so a refused delete
///   restores it. A feature of the kernel's catalog is the version its server sent: <see cref="GetById"/> keeps it as the
///   confirmed one the first time it hands the feature out, so one edited in place (the map's geometry edit, the asset
///   form) and then refused rolls back to it; bulk adds, loads and clears forget the versions they replace.</item>
///   <item><b>Reads by id.</b> <c>GET features/{id}</c> on the entry's client (with the silo's header), kept apart from the
///   catalog cache — so no feature event is raised — and answered by <see cref="GetById"/> afterwards.</item>
/// </list>
/// </summary>
public sealed partial class RestAssetProvider
{
    private const string ScopeIdAttribute = "scopeId";

    private readonly ConcurrentDictionary<string, GeoFeature> _fetched = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _confirmed = new(StringComparer.Ordinal);
    private SiloFeatureWriteAccess _writeAccess = SiloFeatureWriteAccess.None;

    public event EventHandler<FeatureWriteRejectedEventArgs>? WriteRejected;

    /// <summary>The user's write access on the silo (XD01-494); <see cref="SiloFeatureWriteAccess.None"/> for the kernel's
    /// entry, which is not governed by it.</summary>
    public SiloFeatureWriteAccess WriteAccess => Volatile.Read(ref _writeAccess);

    private bool CanWriteSomething => WriteAccess.Edit.Granted || WriteAccess.Delete.Granted;

    public async Task<SiloFeatureWriteAccess> RefreshWriteAccessAsync(CancellationToken ct = default)
    {
        if (!IsSilo) return SiloFeatureWriteAccess.None;

        SiloFeatureWriteAccess access;
        try
        {
            using var response = await _http.GetAsync(new Uri("features/write-access", UriKind.Relative), ct).ConfigureAwait(false);
            access = response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<SiloFeatureWriteAccess>(_opts, ct).ConfigureAwait(false) ?? SiloFeatureWriteAccess.None
                : SiloFeatureWriteAccess.None;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            access = SiloFeatureWriteAccess.None;
        }

        Volatile.Write(ref _writeAccess, access);
        return access;
    }

    // ── Reads by id ───────────────────────────────────────────────────────────

    public async Task<GeoFeature?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        try
        {
            using var response = await _http.GetAsync(FeatureUri(id), ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                _fetched.TryRemove(id, out _);
                _confirmed.TryRemove(id, out _);
                return null;
            }
            if (!response.IsSuccessStatusCode) return Local(id);

            var feature = await response.Content.ReadFromJsonAsync<GeoFeature>(_opts, ct).ConfigureAwait(false);
            if (feature is null) return Local(id);

            _confirmed[id] = JsonSerializer.Serialize(feature, _opts);
            if (_cache.GetById(id) is null) _fetched[id] = feature;
            return feature;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return Local(id);
        }
    }

    private GeoFeature? Fetched(string id) => _fetched.TryGetValue(id, out var feature) ? feature : null;

    /// <summary>The feature as held here: the catalog cache's, else the one read by id (an in-memory lookup).</summary>
    private GeoFeature? Local(string id) => _cache.GetById(id) ?? Fetched(id);

    /// <summary>
    /// <see cref="Local"/> handed out to a caller that may edit it in place before writing it (XD01-548): a catalog feature
    /// without a confirmed version gets the one it has now — the server's, as loaded — so a refused write of the edited
    /// instance rolls back to it.
    /// </summary>
    private GeoFeature? Held(string id)
    {
        var feature = Local(id);
        if (feature is not null && !_confirmed.ContainsKey(id)) _confirmed.TryAdd(id, JsonSerializer.Serialize(feature, _opts));
        return feature;
    }

    /// <summary>Drops the confirmed versions of <paramref name="ids"/>, replaced by a bulk write (XD01-548).</summary>
    private void Forget(IEnumerable<string> ids)
    {
        foreach (var id in ids) _confirmed.TryRemove(id, out _);
    }

    /// <summary>Drops every confirmed version and feature read by id: the catalog was cleared or replaced (XD01-548).</summary>
    private void ForgetAll()
    {
        _confirmed.Clear();
        _fetched.Clear();
    }

    // ── Confirmed writes ──────────────────────────────────────────────────────

    public Task<FeatureWriteResult> AddAsync(GeoFeature feature, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(feature);
        return WriteAsync(FeatureWriteKind.Add, feature.Id, feature,
            () => _cache.Add(feature),
            token => _http.PostAsJsonAsync("features", feature, _opts, token), ct);
    }

    public Task<FeatureWriteResult> UpdateAsync(GeoFeature feature, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(feature);
        return WriteAsync(FeatureWriteKind.Update, feature.Id, feature,
            () => _cache.Update(feature),
            token => _http.PutAsJsonAsync(FeatureUri(feature.Id), feature, _opts, token), ct);
    }

    public async Task<FeatureWriteResult> DeleteAsync(string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        // A silo's feature drawn only from its tiles is not held here: read it first, so a refused delete can put it back
        // (its tile copy stays hidden behind the restored overlay until the next {v}) instead of leaving it hidden. On the
        // caller's context, like the write itself.
        if (IsSilo && WriteAccess.Delete.Granted && Local(id) is null)
            await GetByIdAsync(id, ct).ConfigureAwait(true);
        return await WriteAsync(FeatureWriteKind.Delete, id, null,
            () =>
            {
                // A feature held only as read by id (the kernel's, drawn from its tiles, too) is announced as deleted, so its
                // overlay goes and its tile copy is hidden.
                if (_fetched.TryRemove(id, out _) || IsSilo) _cache.DeleteAndNotify(id);
                else _cache.Delete(id);
            },
            token => _http.DeleteAsync(FeatureUri(id), token), ct).ConfigureAwait(true);
    }

    /// <summary>Whether this entry may send the write: always for the kernel's; for a silo's, what its access covers.</summary>
    private bool MayWrite(FeatureWriteKind kind, GeoFeature? feature)
    {
        if (!IsSilo) return true;
        var access = kind == FeatureWriteKind.Delete ? WriteAccess.Delete : WriteAccess.Edit;
        if (feature is null) return access.Granted;
        return access.Covers(feature.Properties.CustomAttributes.GetValueOrDefault(ScopeIdAttribute));
    }

    private async Task<FeatureWriteResult> WriteAsync(
        FeatureWriteKind kind, string id, GeoFeature? written, Action apply,
        Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken ct)
    {
        if (!MayWrite(kind, written ?? Local(id)))
            return new FeatureWriteResult(FeatureWriteOutcome.NotAllowed, Reason: "You are not allowed to make this change on this silo.");

        var previous = Snapshot(id);
        apply();

        FeatureWriteResult result;
        try
        {
            // ConfigureAwait(true): the rollback below raises the feature events the map follows, which must reach it on the
            // caller's context (the Blazor renderer's) — a silo's background write too — never on a thread-pool thread.
            result = await SendAsync(send, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Restore(id, previous);
            throw;
        }

        if (result.Succeeded)
        {
            Confirm(id, written);
            return result;
        }

        Restore(id, previous);
        WriteRejected?.Invoke(this, new FeatureWriteRejectedEventArgs(id, kind, result));
        return result;
    }

    private static async Task<FeatureWriteResult> SendAsync(Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken ct)
    {
        try
        {
            using var response = await send(ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return FeatureWriteResult.Success;

            var status = (int)response.StatusCode;
            var reason = await ReasonAsync(response, ct).ConfigureAwait(false);
            var outcome = response.StatusCode switch
            {
                HttpStatusCode.Forbidden => FeatureWriteOutcome.Forbidden,
                HttpStatusCode.NotFound => FeatureWriteOutcome.NotFound,
                _ when status < 500 => FeatureWriteOutcome.Rejected,
                _ => FeatureWriteOutcome.Failed,
            };
            return new FeatureWriteResult(outcome, status, reason);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return new FeatureWriteResult(FeatureWriteOutcome.Failed, Reason: "The server could not be reached.");
        }
    }

    /// <summary>The refusal's <c>reason</c> (the silo's), else a problem's <c>detail</c> or <c>title</c>; null when none.</summary>
    private static async Task<string?> ReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body)) return null;
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var name in (string[])["reason", "detail", "title"])
            {
                if (document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 } text)
                    return text;
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The last version the server confirmed, else the local one now — kept as the confirmed one, so a read by id while the
    /// write is in flight doesn't take the unconfirmed version for it; null when there is none.
    /// </summary>
    private string? Snapshot(string id)
    {
        if (_confirmed.TryGetValue(id, out var confirmed)) return confirmed;
        if (Local(id) is not { } local) return null;
        return _confirmed.GetOrAdd(id, JsonSerializer.Serialize(local, _opts));
    }

    private void Confirm(string id, GeoFeature? written)
    {
        if (written is null)
        {
            _confirmed.TryRemove(id, out _);
            return;
        }
        _confirmed[id] = JsonSerializer.Serialize(written, _opts);
    }

    /// <summary>Puts <paramref name="previous"/> back (raising the feature events), or withdraws the feature when there was none.</summary>
    private void Restore(string id, string? previous)
    {
        if (previous is null)
        {
            _fetched.TryRemove(id, out _);
            _confirmed.TryRemove(id, out _);
            // The kernel's entry announces only what it held (a withdrawn create); a silo's hides the tile copy either way.
            if (IsSilo) _cache.DeleteAndNotify(id);
            else _cache.Delete(id);
            return;
        }

        var feature = JsonSerializer.Deserialize<GeoFeature>(previous, _opts);
        if (feature is null) return;
        _cache.Update(feature);
    }

    private static Uri FeatureUri(string id) => new($"features/{Uri.EscapeDataString(id)}", UriKind.Relative);
}
