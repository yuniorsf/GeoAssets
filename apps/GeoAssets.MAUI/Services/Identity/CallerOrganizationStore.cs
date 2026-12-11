using System.Text.Json;

namespace GeoAssets.MAUI.Services.Identity;

/// <summary>
/// XD01-639: the organization the kernel last answered for each signed-in user of this device (keyed by the token's
/// object id), kept in one JSON file in <paramref name="directory"/> (the app's data directory) so a technician who
/// opens the app offline still has theirs. <see cref="Guid.Empty"/> is a remembered "no organization". A missing or
/// unreadable file is an empty store: the next online answer rewrites it.
/// </summary>
internal sealed class CallerOrganizationStore(string directory) : IDisposable
{
    private const string FileName = "caller-organizations.json";

    private readonly SemaphoreSlim _gate = new(1, 1);

    private string FilePath => Path.Combine(directory, FileName);

    /// <summary>The organization remembered for <paramref name="externalObjectId"/>, or null when none is.</summary>
    public async Task<Guid?> GetAsync(string externalObjectId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entries = await ReadAsync(ct).ConfigureAwait(false);
            return entries.TryGetValue(externalObjectId, out var organizationId) ? organizationId : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Remembers <paramref name="organizationId"/> for <paramref name="externalObjectId"/>.</summary>
    public async Task SetAsync(string externalObjectId, Guid organizationId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entries = await ReadAsync(ct).ConfigureAwait(false);
            if (entries.TryGetValue(externalObjectId, out var known) && known == organizationId)
                return;

            entries[externalObjectId] = organizationId;
            Directory.CreateDirectory(directory);
            var temporary = FilePath + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(entries), ct).ConfigureAwait(false);
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<Dictionary<string, Guid>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(FilePath))
            return new(StringComparer.Ordinal);

        try
        {
            var json = await File.ReadAllTextAsync(FilePath, ct).ConfigureAwait(false);
            var entries = JsonSerializer.Deserialize<Dictionary<string, Guid>>(json);
            return entries is null ? new(StringComparer.Ordinal) : new(entries, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new(StringComparer.Ordinal);
        }
    }
}
