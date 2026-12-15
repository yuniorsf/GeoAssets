using FluentAssertions;
using GeoAssets.MAUI.Services;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-687 — <see cref="MauiMapToolPreferenceStore"/>, where the app keeps the map tool bar's remembered choices: the
/// app's <see cref="IPreferences"/> under the bar's key (per user and tenant), read back as written, nothing for a key
/// never written, and a cancelled caller is refused before anything is read or written.
/// </summary>
public sealed class MauiMapToolPreferenceStoreTests
{
    private const string Key = "geoassets.mapTools.user-1.kernel";

    /// <summary>An in-memory <see cref="IPreferences"/> (the default shared container only).</summary>
    private sealed class MemoryPreferences : IPreferences
    {
        public Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);

        public bool ContainsKey(string key, string? sharedName = null) => Values.ContainsKey(key);

        public void Remove(string key, string? sharedName = null) => Values.Remove(key);

        public void Clear(string? sharedName = null) => Values.Clear();

        public void Set<T>(string key, T value, string? sharedName = null) => Values[key] = value;

        public T Get<T>(string key, T defaultValue, string? sharedName = null) =>
            Values.TryGetValue(key, out var value) ? (T)value! : defaultValue;
    }

    private readonly MemoryPreferences _preferences = new();

    private MauiMapToolPreferenceStore Store => new(_preferences);

    [Fact]
    public async Task SetAsync_ThenGetAsync_ReadsTheValueBack()
    {
        await Store.SetAsync(Key, """{"lastSelectTool":"Fence"}""");

        _preferences.Values.Should().ContainKey(Key).WhoseValue.Should().Be("""{"lastSelectTool":"Fence"}""");
        (await Store.GetAsync(Key)).Should().Be("""{"lastSelectTool":"Fence"}""");
    }

    [Fact]
    public async Task GetAsync_OfAKeyNeverWritten_IsNull() =>
        (await Store.GetAsync(Key)).Should().BeNull();

    [Fact]
    public async Task EachKey_KeepsItsOwnValue()
    {
        const string silo = "geoassets.mapTools.user-1.coelba.local";
        await Store.SetAsync(Key, "kernel");
        await Store.SetAsync(silo, "silo");

        (await Store.GetAsync(Key)).Should().Be("kernel");
        (await Store.GetAsync(silo)).Should().Be("silo");
    }

    [Fact]
    public async Task SetAsync_Overwrites()
    {
        await Store.SetAsync(Key, "first");
        await Store.SetAsync(Key, "second");

        (await Store.GetAsync(Key)).Should().Be("second");
    }

    [Fact]
    public async Task ACancelledCaller_IsRefused_AndNothingIsWritten()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await FluentActions.Awaiting(() => Store.SetAsync(Key, "value", cts.Token)).Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Awaiting(() => Store.GetAsync(Key, cts.Token)).Should().ThrowAsync<OperationCanceledException>();
        _preferences.Values.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ABlankKey_IsRefused(string? key)
    {
        await FluentActions.Awaiting(() => Store.GetAsync(key!)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => Store.SetAsync(key!, "value")).Should().ThrowAsync<ArgumentException>();
    }
}
