using System.Globalization;

namespace GeoAssets.Server.Modules.PostgresSpatial;

/// <summary>
/// How the kernel replicas keep each other's feature caches current (XD01-508), section <see cref="SectionName"/>:
/// <see cref="Enabled"/> (default <c>true</c> wherever the <c>postgres-spatial</c> module composes the PostgreSQL catalogs;
/// <c>false</c> = no write is announced and no announcement heard, as before XD01-508) and the delay before subscribing
/// again after a lost subscription (<see cref="ReconnectDelay"/>, doubling up to <see cref="MaxReconnectDelay"/>). An unknown
/// key or an invalid value fails the kernel's startup.
/// </summary>
public sealed record FeatureCacheSyncOptions
{
    public const string SectionName = "GeoAssets:FeatureCacheSync";

    private static readonly string[] Keys = [nameof(Enabled), nameof(ReconnectDelay), nameof(MaxReconnectDelay)];

    /// <summary>The defaults: enabled; 1 s, doubling up to 30 s.</summary>
    public static FeatureCacheSyncOptions Default { get; } = new();

    public bool Enabled { get; init; } = true;

    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The options of <paramref name="configuration"/>'s <see cref="SectionName"/>, validated; the defaults for what it leaves out.</summary>
    /// <exception cref="InvalidOperationException">An unknown key, a value that can't be read, or an invalid delay.</exception>
    public static FeatureCacheSyncOptions From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(SectionName);
        foreach (var child in section.GetChildren())
        {
            if (!Keys.Contains(child.Key, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{section.Path}:{child.Key} is not a setting; expected one of {string.Join(", ", Keys)}.");
        }

        var options = new FeatureCacheSyncOptions
        {
            Enabled = Read(section, nameof(Enabled), Default.Enabled, static v => bool.TryParse(v, out var b) ? b : null),
            ReconnectDelay = Read(section, nameof(ReconnectDelay), Default.ReconnectDelay, ParseDelay),
            MaxReconnectDelay = Read(section, nameof(MaxReconnectDelay), Default.MaxReconnectDelay, ParseDelay),
        };

        try
        {
            return options.Validated();
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new InvalidOperationException($"{section.Path}:{ex.ParamName} is invalid: {ex.Message}", ex);
        }
    }

    /// <summary>Throws unless both delays are positive and <see cref="MaxReconnectDelay"/> is at least <see cref="ReconnectDelay"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A delay is not positive, or the maximum is below the first.</exception>
    public FeatureCacheSyncOptions Validated()
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ReconnectDelay, TimeSpan.Zero, nameof(ReconnectDelay));
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxReconnectDelay, ReconnectDelay, nameof(MaxReconnectDelay));
        return this;
    }

    private static TimeSpan? ParseDelay(string value) =>
        TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var delay) ? delay : null;

    private static T Read<T>(IConfigurationSection section, string key, T fallback, Func<string, T?> parse)
        where T : struct
    {
        var value = section[key];
        if (string.IsNullOrWhiteSpace(value)) return fallback;

        return parse(value.Trim())
            ?? throw new InvalidOperationException($"{section.Path}:{key} is '{value}', which is not a valid {typeof(T).Name}.");
    }
}
